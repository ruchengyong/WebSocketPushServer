// PushServer.Api/Handlers/WebSocketHandler.cs

using Microsoft.AspNetCore.Http;
using PushServer.Core.Models;
using PushServer.Core.Services;
using PushServer.WebSocket.Handlers;

namespace PushServer.Api.Handlers;

/// <summary>
/// WebSocket处理器静态类
/// 负责处理WebSocket连接的建立、消息处理和连接关闭
/// </summary>
public static class WebSocketHandler
{
    /// <summary>
    /// 处理WebSocket连接的入口方法
    /// </summary>
    /// <param name="context">HTTP上下文，包含请求和响应信息</param>
    /// <param name="connectionManager">连接管理器，用于管理所有连接</param>
    /// <returns>表示异步操作的任务</returns>
    public static async Task HandleWebSocket(HttpContext context, IConnectionManager connectionManager)
    {
        // 检查请求是否为WebSocket升级请求
        if (!context.WebSockets.IsWebSocketRequest)
        {
            // 如果不是WebSocket请求，返回400错误
            context.Response.StatusCode = 400;
            return;
        }

        // 接受WebSocket连接请求
        var webSocket = await context.WebSockets.AcceptWebSocketAsync();

        // 生成唯一的连接ID
        var connectionId = Guid.NewGuid().ToString();

        // 获取WebSocketConnection的日志记录器
        var logger = context.RequestServices.GetRequiredService<ILogger<WebSocketConnection>>();

        // 创建WebSocket连接处理器实例
        var connection = new WebSocketConnection(webSocket, connectionId, logger);

        // 将新连接添加到连接管理器
        await connectionManager.AddConnectionAsync(connectionId, connection);

        // 处理WebSocket消息循环
        await connection.ProcessAsync(async message =>
        {
            // 根据消息类型进行不同的处理
            switch (message.Type)
            {
                case "connect" when message.Data != null && message.From != null:
                    // 处理连接认证消息
                    connection.UserId = message.From;
                    connection.UserName = message.Data;                    

                    // 如果是ConnectionManager类型，添加用户连接映射
                    if (connectionManager is Services.ConnectionManager cm)
                    {
                        cm.AddUserConnection(connection.UserId, connectionId);
                    }
                    break;

                case "broadcast" when message.Data != null:
                    // 处理广播消息

                    // 创建广播消息对象
                    var broadcastMessage = new WebSocketMessage
                    {
                        Type = "message",
                        From = message.From ?? "anonymous",
                        Data = $"{message.Data}",
                        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    };

                    // 广播消息到所有连接（排除发送者）
                    await connectionManager.BroadcastAsync(broadcastMessage, connectionId);
                    break;

                case "private" when message.To != null && message.Data != null:
                    // 处理私聊消息

                    // 创建私聊消息对象
                    var privateMessage = new WebSocketMessage
                    {
                        Type = "message",
                        From = message.From ?? connectionId,
                        To = message.To,
                        Data = message.Data,
                        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    };

                    // 发送私聊消息给目标用户
                    await connectionManager.SendToUserAsync(message.To, privateMessage);
                    break;

                case "echo" when message.Data != null:
                    // 处理Echo测试消息

                    // 创建Echo回复消息
                    var echoMessage = new WebSocketMessage
                    {
                        Type = "echo",
                        From = "server",
                        To = message.From,
                        Data = $"Echo: {message.Data}",
                        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    };

                    // 发送Echo回复给发送者
                    await connection.SendAsync(echoMessage);
                    break;
            }

            // 通知连接管理器处理消息（用于统计等）
            await connectionManager.HandleMessageAsync(connectionId, message);
        });

        // 连接关闭后，从连接管理器移除
        await connectionManager.RemoveConnectionAsync(connectionId);
    }
}