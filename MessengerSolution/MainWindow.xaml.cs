using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using Newtonsoft.Json;

namespace MessengerClient;

public partial class MainWindow : Window
{
    private TcpClient? _client;      // TCP-клиент
    private NetworkStream? _stream;  // поток данных
    private string? _userName;       // имя текущего пользователя
    private bool _connected = false; // флаг подключения

    public MainWindow()
    {
        InitializeComponent();
    }

    // Обработчик кнопки "Подключиться" / "Войти"
    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(UserNameBox.Text))
        {
            MessageBox.Show("Введите ваше имя.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _userName = UserNameBox.Text.Trim();

        try
        {
            _client?.Close();
            _client = new TcpClient("127.0.0.1", 5000);
            _stream = _client.GetStream();

            var regMsg = new ChatMessage { Type = "Register", Sender = _userName };
            await SendMessageAsync(regMsg);

            var response = await ReceiveMessageAsync();
            if (response == null || response.Type != "RegisterResult" || !response.Success)
            {
                string error = response?.ErrorMessage ?? "Неизвестная ошибка";
                MessageBox.Show($"Ошибка подключения: {error}", "Регистрация", MessageBoxButton.OK, MessageBoxImage.Error);
                _client.Close();
                return;
            }

            _connected = true;
            ConnectBtn.IsEnabled = false;
            StatusLabel.Text = "Онлайн";
            StatusLabel.Foreground = System.Windows.Media.Brushes.Green;
            ChatListBox.Items.Add("--- Соединение установлено ---");

            _ = Task.Run(ReceiveMessagesLoop);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось подключиться к серверу: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // Бесконечный цикл получения сообщений от сервера
    private async Task ReceiveMessagesLoop()
    {
        try
        {
            while (_connected && _client?.Connected == true)
            {
                var msg = await ReceiveMessageAsync();
                if (msg == null) break;

                Dispatcher.Invoke(() => ProcessIncomingMessage(msg));
            }
        }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() => ChatListBox.Items.Add($"--- Ошибка приёма: {ex.Message} ---"));
        }
        finally
        {
            Dispatcher.Invoke(() =>
            {
                _connected = false;
                ConnectBtn.IsEnabled = true;
                StatusLabel.Text = "Оффлайн";
                StatusLabel.Foreground = System.Windows.Media.Brushes.Red;
                ChatListBox.Items.Add("--- Соединение потеряно ---");
            });
            _client?.Close();
        }
    }

    // Обработка входящих сообщений разных типов
    private void ProcessIncomingMessage(ChatMessage msg)
    {
        switch (msg.Type)
        {
            case "UserList":
                UsersListBox.ItemsSource = msg.OnlineUsers;
                break;
            case "Broadcast":
                ChatListBox.Items.Add($"[Всем] {msg.Sender}: {msg.Content}");
                break;
            case "Private":
                if (msg.Sender == "Сервер")
                    ChatListBox.Items.Add($"⚠️ {msg.Content}");
                else
                    ChatListBox.Items.Add($"[Лично от {msg.Sender}]: {msg.Content}");
                break;
            case "File":
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string savePath = Path.Combine(desktop, msg.Content ?? "file");
                if (msg.FileData != null)
                    File.WriteAllBytes(savePath, msg.FileData);
                ChatListBox.Items.Add($"📁 Файл от {msg.Sender}: {msg.Content} сохранён на рабочий стол");
                break;
            case "FileProgress":
                FileProgressBar.Visibility = Visibility.Collapsed;
                ChatListBox.Items.Add($"ℹ️ {msg.Content}");
                break;
            case "FileError":
                FileProgressBar.Visibility = Visibility.Collapsed;
                MessageBox.Show(msg.Content, "Ошибка отправки файла", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
        }
    }

    // Отправка broadcast (всем)
    private async void SendBroadcast_Click(object sender, RoutedEventArgs e)
    {
        if (!_connected || string.IsNullOrWhiteSpace(MessageTextBox.Text) || _stream == null) return;

        var msg = new ChatMessage
        {
            Type = "Broadcast",
            Sender = _userName,
            Content = MessageTextBox.Text
        };
        await SendMessageAsync(msg);
        ChatListBox.Items.Add($"[Вы всем]: {MessageTextBox.Text}");
        MessageTextBox.Clear();
    }

    // Отправка личного сообщения выбранному пользователю
    private async void SendPrivate_Click(object sender, RoutedEventArgs e)
    {
        if (!_connected || _stream == null) return;
        string? recipient = UsersListBox.SelectedItem as string;
        if (string.IsNullOrEmpty(recipient))
        {
            MessageBox.Show("Выберите получателя из списка онлайн.", "Личное сообщение", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(MessageTextBox.Text)) return;

        var msg = new ChatMessage
        {
            Type = "Private",
            Sender = _userName,
            Recipient = recipient,
            Content = MessageTextBox.Text
        };
        await SendMessageAsync(msg);
        ChatListBox.Items.Add($"[Вы -> {recipient}]: {MessageTextBox.Text}");
        MessageTextBox.Clear();
    }

    // Отправка файла выбранному пользователю
    private async void SendFile_Click(object sender, RoutedEventArgs e)
    {
        if (!_connected || _stream == null) return;
        string? recipient = UsersListBox.SelectedItem as string;
        if (string.IsNullOrEmpty(recipient))
        {
            MessageBox.Show("Выберите получателя.", "Отправка файла", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new OpenFileDialog();
        if (dialog.ShowDialog() == true)
        {
            try
            {
                byte[] fileData = await File.ReadAllBytesAsync(dialog.FileName);
                var msg = new ChatMessage
                {
                    Type = "File",
                    Sender = _userName,
                    Recipient = recipient,
                    Content = Path.GetFileName(dialog.FileName),
                    FileData = fileData
                };
                FileProgressBar.Visibility = Visibility.Visible;
                await SendMessageAsync(msg);
                ChatListBox.Items.Add($"📤 Отправка файла \"{msg.Content}\" пользователю {recipient}...");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при чтении файла: {ex.Message}");
                FileProgressBar.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async Task SendMessageAsync(ChatMessage msg)
    {
        if (_stream == null) return;
        string json = JsonConvert.SerializeObject(msg);
        byte[] data = Encoding.UTF8.GetBytes(json);
        byte[] len = BitConverter.GetBytes(data.Length);
        await _stream.WriteAsync(len, 0, 4);
        await _stream.WriteAsync(data, 0, data.Length);
        await _stream.FlushAsync();
    }

    private async Task<ChatMessage?> ReceiveMessageAsync()
    {
        if (_stream == null) return null;
        try
        {
            byte[] lenBuf = new byte[4];
            int read = await _stream.ReadAsync(lenBuf, 0, 4);
            if (read != 4) return null;
            int length = BitConverter.ToInt32(lenBuf, 0);
            if (length <= 0 || length > 50 * 1024 * 1024) return null;

            byte[] buffer = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int bytes = await _stream.ReadAsync(buffer, offset, length - offset);
                if (bytes == 0) return null;
                offset += bytes;
            }
            string json = Encoding.UTF8.GetString(buffer);
            return JsonConvert.DeserializeObject<ChatMessage>(json);
        }
        catch { return null; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _client?.Close();
        base.OnClosed(e);
    }
}