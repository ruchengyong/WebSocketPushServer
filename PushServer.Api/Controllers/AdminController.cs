// PushServer.Api/Controllers/AdminController.cs

using Microsoft.AspNetCore.Mvc;
using PushServer.Core.Models;
using PushServer.Core.Services;
namespace PushServer.Api.Controllers;

/// <summary>
/// 管理控制器
/// 提供连接管理、用户管理和系统维护等管理功能API
/// 注意：生产环境中这些API应该添加身份验证和授权
/// </summary>
[ApiController]

[Route("api/admin")]  // 基础路由为/api/admin
public class AdminController : ControllerBase
{
    // 连接管理器实例
    private readonly IConnectionManager _connectionManager;

    /// <summary>
    /// 构造函数
    /// </summary>
    /// <param name="connectionManager">连接管理器实例</param>
    public AdminController(IConnectionManager connectionManager)
    {
        _connectionManager = connectionManager;
    }

    /// <summary>
    /// 获取所有连接信息
    /// GET /api/admin/connections
    /// </summary>
    /// <returns>所有连接的详细信息列表</returns>
    [HttpGet("connections")]
    public IActionResult GetAllConnections()
    {
        // 获取所有连接并转换为列表
        var connections = _connectionManager.GetAllConnections().ToList();

        return Ok(new
        {
            // 连接总数
            count = connections.Count,
            // 连接详细信息
            connections = connections,
            // 响应时间戳
            timestamp = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 获取在线用户列表
    /// GET /api/admin/users/online
    /// </summary>
    /// <returns>当前在线用户的ID列表</returns>
    [HttpGet("users/online")]
    public IActionResult GetOnlineUsers()
    {
        // 获取在线用户并转换为列表
        var users = _connectionManager.GetOnlineUsers().ToList();

        return Ok(new
        {
            count = users.Count,
            users = users,
            timestamp = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 获取特定用户的所有连接
    /// GET /api/admin/users/{userId}/connections
    /// </summary>
    /// <param name="userId">用户ID</param>
    /// <returns>该用户的所有连接信息</returns>
    [HttpGet("users/{userId}/connections")]
    public IActionResult GetUserConnections(string userId)
    {
        // 获取用户的所有连接
        var connections = _connectionManager.GetUserConnections(userId).ToList();

        // 检查用户是否存在或是否有连接
        if (!connections.Any())
        {
            // 返回404 Not Found响应
            return NotFound(new
            {
                message = $"用户 '{userId}' 不存在或没有活跃连接",
                userId = userId,
                timestamp = DateTime.UtcNow
            });
        }

        return Ok(new
        {
            userId = userId,
            count = connections.Count,
            connections = connections,
            timestamp = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 断开指定连接
    /// DELETE /api/admin/connections/{connectionId}
    /// </summary>
    /// <param name="connectionId">要断开的连接ID</param>
    /// <returns>断开操作的结果</returns>
    [HttpPost("connections/{connectionId}/delete")]
    public async Task<IActionResult> DisconnectConnection(string connectionId)
    {
        // 尝试断开指定连接
        var success = await _connectionManager.DisconnectAsync(connectionId);

        if (success)
        {
            // 断开成功，返回200 OK
            return Ok(new
            {
                message = $"连接 {connectionId} 已成功断开",
                connectionId = connectionId,
                timestamp = DateTime.UtcNow
            });
        }
        else
        {
            // 连接不存在，返回404 Not Found
            return NotFound(new
            {
                message = $"未找到连接 {connectionId}",
                connectionId = connectionId,
                timestamp = DateTime.UtcNow
            });
        }
    }

    /// <summary>
    /// 断开用户的所有连接
    /// DELETE /api/admin/users/{userId}/connections
    /// </summary>
    /// <param name="userId">要断开连接的用户ID</param>
    /// <returns>断开操作的结果</returns>
    [HttpPost("users/{userId}/delete")]
    public async Task<IActionResult> DisconnectUser(string userId)
    {
        // 断开用户的所有连接
        var disconnectedCount = await _connectionManager.DisconnectUserAsync(userId);

        return Ok(new
        {
            message = $"已断开用户 {userId} 的 {disconnectedCount} 个连接",
            userId = userId,
            disconnectedCount = disconnectedCount,
            timestamp = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 清理空闲连接
    /// POST /api/admin/connections/cleanup
    /// 清理超过指定时间没有活动的连接
    /// </summary>
    /// <param name="timeoutMinutes">空闲超时时间（分钟），默认30分钟</param>
    /// <returns>清理操作的结果</returns>
    [HttpPost("connections/cleanup")]
    public async Task<IActionResult> CleanupIdleConnections([FromQuery] int timeoutMinutes = 30)
    {
        // 检查连接管理器是否支持清理功能
        if (_connectionManager is Services.ConnectionManager cm)
        {
            // 创建空闲超时时间间隔
            var idleTimeout = TimeSpan.FromMinutes(timeoutMinutes);

            // 执行空闲连接清理
            var cleanedCount = await cm.CleanupIdleConnections(idleTimeout);

            return Ok(new
            {
                message = $"已清理 {cleanedCount} 个空闲连接",
                timeoutMinutes = timeoutMinutes,
                cleanedCount = cleanedCount,
                timestamp = DateTime.UtcNow
            });
        }

        // 如果不支持清理功能，返回400 Bad Request
        return BadRequest(new
        {
            message = "连接管理器不支持清理功能",
            timestamp = DateTime.UtcNow
        });
    }


    /// <summary>
    /// 发送私聊消息
    /// POST /api/admin/messages/user
    /// </summary>
    /// <param name="request">包含要发送的消息内容,和用户</param>
    /// <returns>私聊操作的结果</returns>
    [HttpPost("messages/user")]
    public async Task<IActionResult> SendToUserMessage([FromBody] SendToUserRequest request)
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
            To = request.UserId,
            // 消息类型为系统消息
            Type = request.Type,
            // 消息内容
            Data = request.Message,
            // 当前时间戳
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        // 发送消息给所有连接
        var count = await _connectionManager.SendToUserAsync(request.UserId, message);

        // 返回成功响应
        return Ok(new
        {
            message = "消息已发送",
            // 接收消息的连接数量
            recipients = count,
            // 发送的消息内容
            content = $"{request.Type}:{request.Message}",
            timestamp = DateTime.UtcNow
        });
    }
}

/// <summary>
/// 广播请求记录类型
/// 用于接收广播消息的请求体
/// </summary>
/// <param name="Message">要广播的消息内容</param>
public record SendToUserRequest(string UserId, string Message, string Type = "private");