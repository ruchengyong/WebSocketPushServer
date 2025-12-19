// PushServer.Core/Models/WebSocketMessage.cs
using System.Text.Json.Serialization;

namespace PushServer.Core.Models;

/// <summary>
/// WebSocket消息模型
/// 使用JsonPropertyName特性指定JSON字段名
/// </summary>
public class WebSocketMessage
{
    /// <summary>
    /// 消息类型（connect, broadcast, private, echo等）
    /// </summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// 消息数据内容
    /// </summary>
    [JsonPropertyName("data")]
    public string? Data { get; set; }

    /// <summary>
    /// 发送者标识
    /// </summary>
    [JsonPropertyName("from")]
    public string? From { get; set; }

    /// <summary>
    /// 接收者标识（用于私聊消息）
    /// </summary>
    [JsonPropertyName("to")]
    public string? To { get; set; }

    /// <summary>
    /// 消息时间戳（Unix毫秒时间戳）
    /// </summary>
    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }

    /// <summary>
    /// 获取格式化时间
    /// </summary>
    [JsonIgnore]  // 不序列化到JSON
    public DateTimeOffset DateTime => DateTimeOffset.FromUnixTimeMilliseconds(Timestamp);
}