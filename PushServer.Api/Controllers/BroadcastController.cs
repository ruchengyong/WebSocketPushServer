// PushServer.Api/Controllers/BroadcastController.cs

using Microsoft.AspNetCore.Mvc;
using PushServer.Core.Models;
using PushServer.Core.Services;

namespace PushServer.Api.Controllers;

/// <summary>
/// 广播消息控制器
/// 提供通过REST API发送广播消息的功能
/// 用于服务器主动推送消息给所有客户端
/// </summary>
[ApiController]
[Route("api/broadcast")]  // 基础路由为/api/broadcast
public class BroadcastController : ControllerBase
{
    // 连接管理器实例
    private readonly IConnectionManager _connectionManager;

    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="connectionManager">连接管理器实例</param>
    public BroadcastController(IConnectionManager connectionManager)
    {
        _connectionManager = connectionManager;
    }

    /// <summary>
    /// 发送广播消息给所有连接
    /// POST /api/broadcast
    /// </summary>
    /// <param name="request">广播请求，包含要发送的消息内容</param>
    /// <returns>广播操作的结果</returns>
    [HttpPost]
    public async Task<IActionResult> BroadcastMessage([FromBody] BroadcastRequest request)
    {
        // 验证请求消息是否为空
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            // 消息为空，返回400 Bad Request
            return BadRequest(new
            {
                message = "消息内容不能为空",
                timestamp = DateTime.UtcNow
            });
        }

        // 创建WebSocket消息对象
        var message = new WebSocketMessage
        {
            // 消息类型为系统消息
            Type = "system",
            // 消息内容
            Data = request.Message,
            // 当前时间戳
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        // 发送消息给所有连接
        var count = await _connectionManager.SendToAllAsync(message);

        // 返回成功响应
        return Ok(new
        {
            message = "广播消息已发送",
            // 接收消息的连接数量
            recipients = count,
            // 发送的消息内容
            content = request.Message,
            timestamp = DateTime.UtcNow
        });
    }
}

/// <summary>
/// 广播请求记录类型
/// 用于接收广播消息的请求体
/// </summary>
/// <param name="Message">要广播的消息内容</param>
public record BroadcastRequest(string Message);