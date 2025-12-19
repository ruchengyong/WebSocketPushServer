using System.Collections.Concurrent;
using PushServer.Core.Models;

namespace PushServer.Core.Services;

/// <summary>
/// WebSocket 连接上下文接口
/// 表示一个活动的 WebSocket 连接
/// </summary>
public interface IConnectionContext
{
    /// <summary>
    /// 连接的唯一标识符（通常是 GUID）
    /// </summary>
    string ConnectionId { get; }

    /// <summary>
    /// 用户标识符（可选，用户连接时设置）
    /// </summary>
    string? UserId { get; set; }


    /// <summary>
    /// 用户名称
    /// </summary>
    string? UserName { get; set; }

    /// <summary>
    /// 连接建立的时间
    /// </summary>
    DateTime ConnectedAt { get; }

    /// <summary>
    /// 向此连接发送消息
    /// </summary>
    /// <param name="message">要发送的消息</param>
    /// <returns>表示异步操作的值任务</returns>
    ValueTask SendAsync(WebSocketMessage message);

    /// <summary>
    /// 关闭此连接
    /// </summary>
    /// <returns>表示异步操作的值任务</returns>
    ValueTask CloseAsync();
}

/// <summary>
/// 连接管理器接口
/// 管理所有 WebSocket 连接，提供连接管理、消息广播、用户管理等功能
/// </summary>
public interface IConnectionManager
{
    // ========== 连接管理方法 ==========

    /// <summary>
    /// 添加新连接到管理器
    /// </summary>
    /// <param name="connectionId">连接ID</param>
    /// <param name="context">连接上下文</param>
    /// <returns>表示异步操作的值任务</returns>
    ValueTask AddConnectionAsync(string connectionId, IConnectionContext context);

    /// <summary>
    /// 从管理器移除连接
    /// </summary>
    /// <param name="connectionId">要移除的连接ID</param>
    /// <returns>表示异步操作的值任务</returns>
    ValueTask RemoveConnectionAsync(string connectionId);

    /// <summary>
    /// 处理从连接收到的消息
    /// </summary>
    /// <param name="connectionId">发送消息的连接ID</param>
    /// <param name="message">收到的消息</param>
    /// <returns>表示异步操作的值任务</returns>
    ValueTask HandleMessageAsync(string connectionId, WebSocketMessage message);

    // ========== 消息发送方法 ==========

    /// <summary>
    /// 向所有连接发送消息
    /// </summary>
    /// <param name="message">要发送的消息</param>
    /// <returns>发送成功的连接数量</returns>
    ValueTask<int> SendToAllAsync(WebSocketMessage message);

    /// <summary>
    /// 向特定用户的所有连接发送消息（私聊）
    /// </summary>
    /// <param name="userId">目标用户ID</param>
    /// <param name="message">要发送的消息</param>
    /// <returns>发送成功的连接数量</returns>
    ValueTask<int> SendToUserAsync(string userId, WebSocketMessage message);

    /// <summary>
    /// 广播消息到所有连接，可以排除特定连接
    /// </summary>
    /// <param name="message">要广播的消息</param>
    /// <param name="excludeConnectionId">要排除的连接ID（通常为发送者）</param>
    /// <returns>发送成功的连接数量</returns>
    ValueTask<int> BroadcastAsync(WebSocketMessage message, string? excludeConnectionId = null);

    // ========== 统计和查询方法 ==========

    /// <summary>
    /// 获取当前活跃连接数量
    /// </summary>
    /// <returns>连接数量</returns>
    int GetConnectionCount();

    /// <summary>
    /// 获取服务器接收到的总消息数
    /// </summary>
    /// <returns>总消息数</returns>
    long GetTotalMessages();

    // ========== 用户管理方法 ==========

    /// <summary>
    /// 添加用户连接映射（将用户ID与连接ID关联）
    /// </summary>
    /// <param name="userId">用户ID</param>
    /// <param name="connectionId">连接ID</param>
    void AddUserConnection(string userId, string connectionId);

    /// <summary>
    /// 移除用户连接映射
    /// </summary>
    /// <param name="userId">用户ID</param>
    /// <param name="connectionId">连接ID</param>
    void RemoveUserConnection(string userId, string connectionId);

    // ========== 查询接口 ==========

    /// <summary>
    /// 获取所有在线用户的ID列表
    /// </summary>
    /// <returns>在线用户ID的枚举</returns>
    IEnumerable<string> GetOnlineUsers();

    /// <summary>
    /// 获取所有连接的详细信息
    /// </summary>
    /// <returns>连接信息枚举</returns>
    IEnumerable<ConnectionUserInfo> GetAllConnections();

    /// <summary>
    /// 获取特定用户的所有连接信息
    /// </summary>
    /// <param name="userId">用户ID</param>
    /// <returns>该用户的连接信息枚举</returns>
    IEnumerable<ConnectionUserInfo> GetUserConnections(string userId);

    // ========== 连接操作方法 ==========

    /// <summary>
    /// 主动断开指定连接
    /// </summary>
    /// <param name="connectionId">要断开的连接ID</param>
    /// <returns>是否成功断开</returns>
    ValueTask<bool> DisconnectAsync(string connectionId);

    /// <summary>
    /// 断开特定用户的所有连接
    /// </summary>
    /// <param name="userId">要断开的用户ID</param>
    /// <returns>成功断开的连接数量</returns>
    ValueTask<int> DisconnectUserAsync(string userId);
}

