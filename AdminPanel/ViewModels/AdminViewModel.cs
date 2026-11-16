using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using AdminPanel.Database;
using AdminPanel.Models;
using AdminPanel.Networking;
using System.IO;
using AdminPanel.Services;
using Microsoft.Win32;

namespace AdminPanel.ViewModels;

public sealed class AdminViewModel : INotifyPropertyChanged
{
    private readonly DatabaseService _db;
    private readonly WebSocketServer _server;

    public ObservableCollection<AgentRecord> Agents { get; } = new();
    public ObservableCollection<ComponentItem> SelectedAgentComponents { get; } = new();

    private AgentRecord? _selectedAgent;
    public AgentRecord? SelectedAgent
    {
        get => _selectedAgent;
        set
        {
            _selectedAgent = value;
            OnPropertyChanged();
            LoadAgentComponents(value?.NodeId);
        }
    }

    private string _status = "Остановлен";
    public string Status
    {
        get => _status;
        set { _status = value; OnPropertyChanged(); }
    }

    private string _agentUrl = "Нажмите «Запустить», чтобы получить ссылку";
    public string AgentUrl
    {
        get => _agentUrl;
        set { _agentUrl = value; OnPropertyChanged(); }
    }

    private bool _isRunning;

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand CopyUrlCommand { get; }
    public ICommand ClearDbCommand { get; }
    public ICommand ExportExcelCommand { get; }

    public AdminViewModel(DatabaseService db)
    {
        _db = db;
        Logger.Log("AdminViewModel: инициализация.");

        _server = new WebSocketServer(_db);
        _server.AgentConnected += OnAgentConnected;
        _server.Error += msg =>
        {
            Logger.LogWarn($"WebSocketServer: {msg}");
            UpdateStatus($"Ошибка: {msg}");
        };

        StartCommand = new RelayCommand(_ => Start(), _ => !_isRunning);
        StopCommand = new RelayCommand(_ => Stop(), _ => _isRunning);

        CopyUrlCommand = new RelayCommand(_ =>
        {
            if (!string.IsNullOrWhiteSpace(AgentUrl) && _isRunning)
            {
                Clipboard.SetText(AgentUrl);
                Logger.Log("URL агента скопирован в буфер обмена.");
            }
        }, _ => _isRunning);

        ClearDbCommand = new RelayCommand(_ => ClearDatabase());
        ExportExcelCommand = new RelayCommand(_ => ExportToExcel(), _ => Agents.Count > 0);

        LoadAgents();
        Logger.Log("AdminViewModel: инициализация завершена.");
    }

    private void Start()
    {
        try
        {
            Logger.Log("Запуск WebSocket-сервера...");

            // Временно подписываемся на ошибку, чтобы поймать провал запуска
            bool startFailed = false;
            Action<string> errorHandler = (msg) => startFailed = true;
            _server.Error += errorHandler;

            _server.Start();

            _server.Error -= errorHandler;

            if (startFailed)
            {
                Logger.LogWarn("Сервер не запустился, UI остается в состоянии 'Остановлен'.");
                return; // Выходим, не меняя _isRunning на true
            }

            _isRunning = true;
            string localIp = "localhost";
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                var ip = host.AddressList.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip != null) localIp = ip.ToString();
            }
            catch (Exception ex)
            {
                Logger.LogWarn($"Не удалось определить локальный IP, используется localhost: {ex.Message}");
            }

            AgentUrl = $"ws://{localIp}:9000/";
            UpdateStatus("Слушаю порт 9000");
            CommandManager.InvalidateRequerySuggested();

            Logger.Log($"Сервер запущен. URL агента: {AgentUrl}");
        }
        catch (Exception ex)
        {
            Logger.LogError("Не удалось запустить сервер", ex);
            MessageBox.Show($"Не удалось запустить сервер: {ex.Message}",
                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Stop()
    {
        Logger.Log("Остановка WebSocket-сервера...");
        _server.Stop();
        _isRunning = false;
        AgentUrl = "Нажмите «Запустить», чтобы получить ссылку";
        UpdateStatus("Остановлен");
        CommandManager.InvalidateRequerySuggested();
        Logger.Log("Сервер остановлен.");
    }

    private void OnAgentConnected()
    {
        Logger.Log("Событие: подключён новый агент.");
        Application.Current.Dispatcher.Invoke(LoadAgents);
    }

    private void LoadAgents()
    {
        var previousId = _selectedAgent?.NodeId;

        Agents.Clear();
        foreach (var a in _db.GetAllAgents())
            Agents.Add(a);

        if (previousId is not null)
            SelectedAgent = Agents.FirstOrDefault(a => a.NodeId == previousId);

        Logger.Log($"Список агентов загружен. Всего: {Agents.Count}.");
    }

    private void LoadAgentComponents(string? nodeId)
    {
        SelectedAgentComponents.Clear();
        if (string.IsNullOrWhiteSpace(nodeId)) return;

        foreach (var item in _db.GetLatestComponents(nodeId))
        {
            SelectedAgentComponents.Add(item);
        }

        Logger.Log($"Комплектующие агента {nodeId} загружены. Позиций: {SelectedAgentComponents.Count}.");
    }

    private void ClearDatabase()
    {
        var result = MessageBox.Show(
            "Вы уверены, что хотите полностью очистить базу данных?\nВсе сохраненные агенты и их комплектующие будут удалены безвозвратно.",
            "Подтверждение очистки",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes)
        {
            try
            {
                Logger.Log("Запрошена очистка базы данных.");
                _db.ClearAllData();

                SelectedAgent = null;
                LoadAgents();

                UpdateStatus("База данных успешно очищена");
                Logger.Log("База данных успешно очищена.");
            }
            catch (Exception ex)
            {
                Logger.LogError("Ошибка при очистке БД", ex);
                MessageBox.Show($"Ошибка при очистке БД: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        else
        {
            Logger.Log("Очистка базы данных отменена пользователем.");
        }
    }

    private void ExportToExcel()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт в Excel",
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = $"AdminPanel_{DateTime.Now:yyyy-MM-dd_HH-mm}.xlsx"
        };

        if (dialog.ShowDialog() != true)
        {
            Logger.Log("Экспорт в Excel отменён пользователем.");
            return;
        }

        try
        {
            Logger.Log($"Экспорт в Excel: {dialog.FileName}");
            ExcelExporter.Export(
                dialog.FileName,
                _db.GetAllAgents(),
                _db.GetAllLatestComponents());

            UpdateStatus($"Экспортировано: {Path.GetFileName(dialog.FileName)}");
            Logger.Log($"Экспорт в Excel завершён: {dialog.FileName}");
        }
        catch (IOException)
        {
            Logger.LogWarn("Не удалось записать файл Excel (возможно, открыт в Excel).");
            MessageBox.Show("Не удалось записать файл. Возможно, он открыт в Excel — закройте его и повторите.",
                "Ошибка экспорта", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Logger.LogError("Ошибка экспорта в Excel", ex);
            MessageBox.Show($"Ошибка экспорта: {ex.Message}",
                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateStatus(string msg)
    {
        if (Application.Current.Dispatcher.CheckAccess())
            Status = msg;
        else
            Application.Current.Dispatcher.Invoke(() => Status = msg);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}