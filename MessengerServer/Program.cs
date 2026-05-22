using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using MessengerServer;

class Program
{
    private static TcpListener? _listener;
    private static readonly Dictionary<string, TcpClient> _clients = new();
    private static readonly object _lockObj = new();

    static async Task Main(string[] args)
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, 5000);
            _listener.Start();
            Console.WriteLine("Сервер запущен на порту 5000. Ожидание клиентов...");

            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                _ = Task.Run(() => HandleClient(client));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Критическая ошибка: {ex.Message}");
            Console.ReadKey();
        }
    }

    private static async Task HandleClient(TcpClient client)
    {
        string? userName = null;
        var stream = client.GetStream();

        try
        {
            // Регистрация
            var registerMsg = await ReceiveMessageAsync(stream);
            if (registerMsg?.Type != "Register" || string.IsNullOrWhiteSpace(registerMsg.Sender))
            {
                client.Close();
                return;
            }

            lock (_lockObj)
            {
                if (_clients.ContainsKey(registerMsg.Sender))
                {
                    var reject = new ChatMessage { Type = "RegisterResult", Success = false, ErrorMessage = "Имя уже занято" };
                    SendMessageAsync(stream, reject).Wait();
                    client.Close();
                    return;
                }
                userName = registerMsg.Sender;
                _clients[userName] = client;
            }

            var accept = new ChatMessage { Type = "RegisterResult", Success = true };
            await SendMessageAsync(stream, accept);
            Console.WriteLine($"[+] {userName} подключился. Всего: {_clients.Count}");
            await BroadcastUserList();

            // Цикл приёма сообщений
            while (true)
            {
                var msg = await ReceiveMessageAsync(stream);
                if (msg == null) break;

                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {userName}: {msg.Type}");

                switch (msg.Type)
                {
                    case "Broadcast":
                        await BroadcastToAll(msg, userName);
                        break;
                    case "Private":
                        await SendPrivateMessage(msg);
                        break;
                    case "File":
                        await ForwardFile(msg);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ошибка с {userName}: {ex.Message}");
        }
        finally
        {
            lock (_lockObj)
            {
                if (userName != null && _clients.ContainsKey(userName))
                    _clients.Remove(userName);
            }
            client.Close();
            Console.WriteLine($"[-] {userName ?? "неизвестный"} отключился. Осталось: {_clients.Count}");
            await BroadcastUserList();
        }
    }

    private static async Task BroadcastToAll(ChatMessage msg, string sender)
    {
        msg.Type = "Broadcast";
        foreach (var pair in _clients)
        {
            if (pair.Key != sender && pair.Value.Connected)
            {
                try
                {
                    await SendMessageAsync(pair.Value.GetStream(), msg);
                }
                catch { }
            }
        }
        // Отправить себе
        if (_clients.TryGetValue(sender, out var selfClient) && selfClient.Connected)
            await SendMessageAsync(selfClient.GetStream(), msg);
    }

    private static async Task SendPrivateMessage(ChatMessage msg)
    {
        if (string.IsNullOrEmpty(msg.Recipient)) return;

        lock (_lockObj)
        {
            if (!_clients.ContainsKey(msg.Recipient))
            {
                var errorMsg = new ChatMessage
                {
                    Type = "Private",
                    Sender = "Сервер",
                    Recipient = msg.Sender,
                    Content = $"Пользователь {msg.Recipient} не в сети"
                };
                if (_clients.TryGetValue(msg.Sender!, out var senderClient) && senderClient.Connected)
                    SendMessageAsync(senderClient.GetStream(), errorMsg).Wait();
                return;
            }
        }

        var recipientClient = _clients[msg.Recipient];
        if (recipientClient.Connected)
            await SendMessageAsync(recipientClient.GetStream(), msg);
    }

    private static async Task ForwardFile(ChatMessage msg)
    {
        if (string.IsNullOrEmpty(msg.Recipient)) return;

        lock (_lockObj)
        {
            if (!_clients.ContainsKey(msg.Recipient))
            {
                var error = new ChatMessage
                {
                    Type = "FileError",
                    Sender = "Сервер",
                    Recipient = msg.Sender,
                    Content = $"Невозможно отправить файл: пользователь {msg.Recipient} не в сети"
                };
                if (_clients.TryGetValue(msg.Sender!, out var senderClient) && senderClient.Connected)
                    SendMessageAsync(senderClient.GetStream(), error).Wait();
                return;
            }
        }

        var targetClient = _clients[msg.Recipient];
        if (targetClient.Connected)
        {
            await SendMessageAsync(targetClient.GetStream(), msg);
            var successNotify = new ChatMessage
            {
                Type = "FileProgress",
                Sender = "Сервер",
                Recipient = msg.Sender,
                Content = $"Файл \"{msg.Content}\" доставлен {msg.Recipient}"
            };
            if (_clients.TryGetValue(msg.Sender!, out var senderClient) && senderClient.Connected)
                await SendMessageAsync(senderClient.GetStream(), successNotify);
        }
    }

    private static async Task BroadcastUserList()
    {
        List<string> userList;
        lock (_lockObj) userList = _clients.Keys.ToList();

        var listMsg = new ChatMessage { Type = "UserList", OnlineUsers = userList };
        foreach (var pair in _clients)
        {
            try
            {
                if (pair.Value.Connected)
                    await SendMessageAsync(pair.Value.GetStream(), listMsg);
            }
            catch { }
        }
    }

    private static async Task<ChatMessage?> ReceiveMessageAsync(NetworkStream stream)
    {
        try
        {
            byte[] lenBuf = new byte[4];
            int read = await stream.ReadAsync(lenBuf, 0, 4);
            if (read != 4) return null;
            int length = BitConverter.ToInt32(lenBuf, 0);
            if (length <= 0 || length > 50 * 1024 * 1024) return null;

            byte[] buffer = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int bytes = await stream.ReadAsync(buffer, offset, length - offset);
                if (bytes == 0) return null;
                offset += bytes;
            }
            string json = Encoding.UTF8.GetString(buffer);
            return JsonConvert.DeserializeObject<ChatMessage>(json);
        }
        catch { return null; }
    }

    private static async Task SendMessageAsync(NetworkStream stream, ChatMessage msg)
    {
        string json = JsonConvert.SerializeObject(msg);
        byte[] data = Encoding.UTF8.GetBytes(json);
        byte[] len = BitConverter.GetBytes(data.Length);
        await stream.WriteAsync(len, 0, 4);
        await stream.WriteAsync(data, 0, data.Length);
        await stream.FlushAsync();
    }
}