using Newtonsoft.Json;

namespace MessengerClient;

public class ChatMessage
{
    public string? Type { get; set; }
    public string? Sender { get; set; }
    public string? Recipient { get; set; }
    public string? Content { get; set; }
    public byte[]? FileData { get; set; }
    public List<string>? OnlineUsers { get; set; }
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
}