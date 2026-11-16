using AdminPanel.Database;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace AdminPanel.Networking;

public sealed class WebSocketServer
{
    private readonly DatabaseService _db;
    private readonly int _port;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    // Блокировка для потокобезопасности (чтобы Start и Stop не конфликтовали)
    private readonly object _lock = new object();

    public event Action? AgentConnected;
    public event Action<string>? Error;

    public WebSocketServer(DatabaseService db, int port = 9000)
    {
        _db = db;
        _port = port;
        Logger.Log($"WebSocketServer создан. Порт: {_port}.");
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_listener != null && _listener.IsListening)
            {
                Logger.LogWarn("Start() вызван повторно — сервер уже слушает порт.");
                return;
            }

            // Если старый объект остался, но мертв — принудительно зачищаем
            CleanupListener();

            Logger.Log($"Запуск HttpListener на порту {_port}...");
            var newListener = new HttpListener();
            newListener.Prefixes.Add($"http://+:{_port}/");

            try
            {
                newListener.Start();
                _listener = newListener; // Присваиваем только после успешного старта
                Logger.Log($"HttpListener запущен на http://+:{_port}/");
            }
            catch (HttpListenerException ex) when (ex.ErrorCode == 5) // Нет прав
            {
                Logger.LogWarn($"Нет прав на http://+:{_port}/. Откат на localhost.");
                newListener.Close(); // Уничтожаем сломанный объект

                // Создаем НОВЫЙ для отката
                newListener = new HttpListener();
                newListener.Prefixes.Add($"http://localhost:{_port}/");

                try
                {
                    newListener.Start();
                    _listener = newListener;
                    Logger.Log($"HttpListener запущен на http://localhost:{_port}/");
                    Error?.Invoke("Нет прав для сети. Сервер работает только для localhost. Запустите от имени Администратора.");
                }
                catch (Exception inner)
                {
                    Logger.LogError("Не удалось запустить HttpListener на localhost", inner);
                    newListener.Close();
                    Error?.Invoke($"Не удалось запустить сервер: {inner.Message}");
                    return; // Выходим, если не удалось
                }
            }
            catch (Exception ex)
            {
                Logger.LogError("Не удалось запустить HttpListener", ex);
                newListener.Close();
                Error?.Invoke($"Не удалось запустить сервер: {ex.Message}");
                return; // Выходим, если не удалось
            }

            _cts = new CancellationTokenSource();
            _ = Task.Run(() => AcceptLoop(_cts.Token));
            Logger.Log("Цикл приёма подключений запущен.");
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            Logger.Log("Остановка WebSocketServer...");

            _cts?.Cancel();
            CleanupListener();

            _cts?.Dispose();
            _cts = null;

            Logger.Log("WebSocketServer остановлен.");
        }
    }

    private void CleanupListener()
    {
        if (_listener != null)
        {
            try
            {
                if (_listener.IsListening)
                    _listener.Stop();
                _listener.Close();
            }
            catch (Exception ex)
            {
                Logger.LogWarn($"Ошибка при очистке HttpListener: {ex.Message}");
            }
            finally
            {
                _listener = null;
            }
        }
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListener? currentListener;
            lock (_lock)
            {
                currentListener = _listener;
            }

            if (currentListener == null) break;

            HttpListenerContext context;
            try
            {
                context = await currentListener.GetContextAsync();
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Logger.LogWarn($"AcceptLoop: ожидание контекста прервано: {ex.Message}");
                break;
            }

            if (!context.Request.IsWebSocketRequest)
            {
                var remoteIp = context.Request.RemoteEndPoint?.Address.ToString() ?? "unknown";
                Logger.LogWarn($"Отклонено не-WebSocket подключение от {remoteIp} (HTTP 400).");
                context.Response.StatusCode = 400;
                context.Response.Close();
                continue;
            }

            try
            {
                var wsContext = await context.AcceptWebSocketAsync(subProtocol: null);
                Logger.Log("WebSocket-соединение принято, клиент передан в HandleClient.");
                _ = Task.Run(() => HandleClient(wsContext.WebSocket, context, ct));
            }
            catch (Exception ex)
            {
                Logger.LogError("Ошибка при AcceptWebSocketAsync", ex);
                Error?.Invoke($"Ошибка Accept: {ex.Message}");
            }
        }

        Logger.Log("AcceptLoop завершён.");
    }

    private async Task HandleClient(WebSocket ws, HttpListenerContext context, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        var remoteIp = context.Request.RemoteEndPoint?.Address.ToString() ?? "unknown";

        Logger.Log($"Клиент подключён: {remoteIp}.");

        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    Logger.Log($"Клиент {remoteIp} отправил Close. Закрываем соединение.");
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct);
                    break;
                }

                ms.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;

                var json = Encoding.UTF8.GetString(ms.ToArray());
                ms.SetLength(0);

                Logger.Log($"Получено сообщение от {remoteIp} ({json.Length} байт).");

                try
                {
                    _db.SaveFromJson(json, remoteIp, "windows");
                    Logger.Log($"Сообщение от {remoteIp} сохранено в БД.");
                }
                catch (Exception dbEx)
                {
                    Logger.LogError($"Ошибка сохранения сообщения от {remoteIp} в БД", dbEx);
                }

                AgentConnected?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            Logger.Log($"HandleClient: соединение с {remoteIp} отменено (Cancel).");
        }
        catch (WebSocketException wsEx)
        {
            Logger.LogWarn($"WebSocket-ошибка у {remoteIp}: {wsEx.Message}");
            Error?.Invoke($"Ошибка клиента: {wsEx.Message}");
        }
        catch (Exception ex)
        {
            Logger.LogError($"Неожиданная ошибка в HandleClient ({remoteIp})", ex);
            Error?.Invoke($"Ошибка клиента: {ex.Message}");
        }
        finally
        {
            try { ws.Dispose(); } catch { }
            Logger.Log($"Клиент отключён: {remoteIp}.");
        }
    }
}