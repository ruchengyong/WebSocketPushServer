using Microsoft.Extensions.Logging;
using PushServer.Core.Models;
using PushServer.Core.Services;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace PushServer.WebSocket.Handlers;

/// <summary>
/// WebSocket 连接处理类
/// 包装 WebSocket 连接，提供消息收发、连接管理功能
/// </summary>
public class WebSocketConnection : IConnectionContext
{
    private readonly System.Net.WebSockets.WebSocket _webSocket;
    private readonly Channel<WebSocketMessage> _sendChannel;
    private readonly CancellationTokenSource _cts;
    private readonly ILogger<WebSocketConnection> _logger;

    /// <summary>
    /// 连接的唯一标识符
    /// </summary>
    public string ConnectionId { get; }

    /// <summary>
    /// 用户标识符（可读写）
    /// 当用户发送 connect 消息时设置此属性
    /// </summary>
    public string? UserId { get; set; }


    /// <summary>
    /// 用户名称（可读写）
    /// 当用户发送 connect 消息时设置此属性
    /// </summary>
    public string? UserName { get; set; }

    /// <summary>
    /// 连接建立的时间（UTC）
    /// </summary>
    public DateTime ConnectedAt { get; }

    /// <summary>
    /// 构造函数，初始化 WebSocket 连接
    /// </summary>
    /// <param name="webSocket">底层的 WebSocket 对象</param>
    /// <param name="connectionId">连接的唯一标识符</param>
    /// <param name="logger">日志记录器</param>
    public WebSocketConnection(
        System.Net.WebSockets.WebSocket webSocket,
        string connectionId,
        ILogger<WebSocketConnection> logger)
    {
        _webSocket = webSocket;
        ConnectionId = connectionId;
        _logger = logger;

        // 创建有界通道用于异步消息发送
        // 容量：1000条消息，满时等待，单读者单写者模式
        _sendChannel = Channel.CreateBounded<WebSocketMessage>(
            new BoundedChannelOptions(1000)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });

        _cts = new CancellationTokenSource();
        ConnectedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// 处理 WebSocket 连接的生命周期
    /// 启动发送和接收循环，管理连接状态
    /// </summary>
    /// <param name="onMessageReceived">消息接收回调函数</param>
    /// <returns>表示异步操作的任务</returns>
    public async Task ProcessAsync(Func<WebSocketMessage, Task> onMessageReceived)
    {
        // 启动发送循环（后台运行）
        var sendTask = SendLoopAsync();

        try
        {
            // 执行接收循环（前台运行，阻塞直到连接关闭）
            await ReceiveLoopAsync(onMessageReceived);
        }
        finally
        {
            // 无论接收循环如何结束，都取消操作
            _cts.Cancel();

            // 等待发送循环优雅结束
            await sendTask;

            // 确保 WebSocket 正确关闭
            EnsureWebSocketClosed();
        }
    }

    /// <summary>
    /// 发送消息循环
    /// 从发送通道读取消息并发送到 WebSocket
    /// </summary>
    /// <returns>表示异步操作的任务</returns>
    private async Task SendLoopAsync()
    {
        try
        {
            // 异步遍历发送通道中的所有消息
            await foreach (var message in _sendChannel.Reader.ReadAllAsync(_cts.Token))
            {
                try
                {
                    // 序列化消息为 JSON
                    var messageJson = JsonSerializer.Serialize(message);
                    var bytes = Encoding.UTF8.GetBytes(messageJson);

                    // 发送消息到 WebSocket
                    await _webSocket.SendAsync(
                        new ArraySegment<byte>(bytes),
                        WebSocketMessageType.Text,
                        endOfMessage: true,
                        _cts.Token);

                    _logger.LogDebug("消息已发送到 {ConnectionId}: {MessageType}",
                        ConnectionId, message.Type);
                }
                catch (OperationCanceledException)
                {
                    // 正常取消，退出循环
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "发送消息到 {ConnectionId} 时出错", ConnectionId);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消，不记录错误
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "发送循环中出错");
        }
    }

    /// <summary>
    /// 接收消息循环
    /// 持续从 WebSocket 接收消息并处理
    /// </summary>
    /// <param name="onMessageReceived">消息处理回调</param>
    /// <returns>表示异步操作的任务</returns>
    private async Task ReceiveLoopAsync(Func<WebSocketMessage, Task> onMessageReceived)
    {
        try
        {
            var buffer = new byte[4096]; // 4KB 接收缓冲区

            // 当 WebSocket 打开且未取消时持续接收
            while (_webSocket.State == WebSocketState.Open && !_cts.Token.IsCancellationRequested)
            {
                // 异步接收消息
                var result = await _webSocket.ReceiveAsync(
                    new ArraySegment<byte>(buffer), _cts.Token);

                // 处理关闭消息
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await _webSocket.CloseAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "客户端关闭连接",
                        CancellationToken.None);
                    break;
                }

                // 处理文本消息
                if (result.MessageType == WebSocketMessageType.Text && result.Count > 0)
                {
                    await ProcessTextMessage(buffer, result.Count, onMessageReceived);
                }
                else if (result.MessageType == WebSocketMessageType.Binary)
                {
                    // 不支持二进制消息
                    await HandleBinaryMessageNotSupported();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消，不记录错误
            _logger.LogDebug("接收循环已取消");
        }
        catch (WebSocketException wsEx)
        {
            _logger.LogInformation(wsEx, "WebSocket 连接已关闭");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "接收循环中出错");
        }
    }

    /// <summary>
    /// 处理文本消息
    /// </summary>
    private async Task ProcessTextMessage(byte[] buffer, int count, Func<WebSocketMessage, Task> onMessageReceived)
    {
        try
        {
            // 将字节转换为字符串
            var messageJson = Encoding.UTF8.GetString(buffer, 0, count);

            // 反序列化为消息对象
            var message = JsonSerializer.Deserialize<WebSocketMessage>(messageJson);

            if (message != null)
            {
                // 处理连接消息：设置 UserId
                if (message.Type == "connect" && message.Data != null && message.From != null)
                {
                    UserId = message.From;
                    UserName = message.Data;                   

                    _logger.LogInformation("用户 {UserId} {UserName}通过连接 {ConnectionId} 认证", UserId, UserName, ConnectionId);
                }

                // 调用外部消息处理器
                await onMessageReceived(message);
            }
        }
        catch (JsonException jsonEx)
        {
            _logger.LogWarning(jsonEx, "收到无效的 JSON 消息");

            // 发送错误消息给客户端
            await SendAsync(new WebSocketMessage
            {
                Type = "error",
                Data = "消息格式无效",
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理消息时出错");
        }
    }

    /// <summary>
    /// 处理不支持的二进制消息
    /// </summary>
    private async Task HandleBinaryMessageNotSupported()
    {
        _logger.LogWarning("不支持二进制消息");

        await SendAsync(new WebSocketMessage
        {
            Type = "error",
            Data = "不支持二进制消息",
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }

    /// <summary>
    /// 确保 WebSocket 正确关闭
    /// </summary>
    private async void EnsureWebSocketClosed()
    {
        if (_webSocket.State == WebSocketState.Open ||
            _webSocket.State == WebSocketState.CloseReceived)
        {
            try
            {
                await _webSocket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "连接结束",
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "关闭 WebSocket 时出错");
            }
        }
    }

    /// <summary>
    /// 向此连接发送消息
    /// 将消息加入发送队列，由发送循环异步发送
    /// </summary>
    /// <param name="message">要发送的消息</param>
    /// <returns>表示异步操作的值任务</returns>
    public async ValueTask SendAsync(WebSocketMessage message)
    {
        try
        {
            // 如果已取消，直接返回
            if (_cts.IsCancellationRequested)
                return;

            // 将消息写入发送通道
            await _sendChannel.Writer.WriteAsync(message, _cts.Token);
        }
        catch (ChannelClosedException)
        {
            _logger.LogDebug("通道已关闭，无法发送消息");
        }
        catch (OperationCanceledException)
        {
            // 正常取消，不记录错误
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "将消息加入队列时出错");
        }
    }

    /// <summary>
    /// 关闭此连接
    /// 取消所有操作并关闭 WebSocket
    /// </summary>
    /// <returns>表示异步操作的值任务</returns>
    public async ValueTask CloseAsync()
    {
        try
        {
            // 取消所有正在进行的操作
            _cts.Cancel();

            // 如果 WebSocket 仍然打开，发送关闭帧
            if (_webSocket.State == WebSocketState.Open)
            {
                await _webSocket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "服务器关闭连接",
                    CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "关闭 WebSocket 连接时出错");
        }
    }

    /// <summary>
    /// 释放资源
    /// 取消 CancellationTokenSource 并释放其资源
    /// </summary>
    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}