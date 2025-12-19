using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PushServer.Api.Utils;
using PushServer.Core.Models;
using PushServer.Core.Services;
using System.Collections.Concurrent;
using System.Net;

namespace PushServer.Api.Services;

/// <summary>
/// 连接管理器实现类
/// 负责管理所有 WebSocket 连接，包括连接跟踪、消息分发、用户映射等
/// 使用线程安全的数据结构支持高并发
/// </summary>
public class ConnectionManager : IConnectionManager
{
    // ========== 私有字段 ==========

    /// <summary>
    /// 所有活跃连接的字典，键为 ConnectionId，值为连接上下文
    /// 使用 ConcurrentDictionary 保证线程安全
    /// </summary>
    private readonly ConcurrentDictionary<string, IConnectionContext> _connections = new();

    /// <summary>
    /// 用户到连接的映射字典，键为用户ID，值为该用户的所有连接ID集合
    /// 用于支持用户多设备同时在线
    /// </summary>
    private readonly ConcurrentDictionary<string, HashSet<string>> _userConnections = new();

    /// <summary>
    /// 连接元数据字典，存储连接的附加信息（IP、User-Agent等）
    /// </summary>
    private readonly ConcurrentDictionary<string, ConnectionMetadata> _connectionMetadata = new();

    /// <summary>
    /// 连接统计字典，记录每个连接的消息统计
    /// </summary>
    private readonly ConcurrentDictionary<string, ConnectionStats> _connectionStats = new();

    /// <summary>
    /// 服务器接收到的总消息数（原子操作）
    /// </summary>
    private long _totalMessages = 0;

    /// <summary>
    /// 日志记录器
    /// </summary>
    private readonly ILogger<ConnectionManager> _logger;

    /// <summary>
    /// HTTP上下文访问器，用于获取客户端IP和User-Agent
    /// </summary>
    private readonly IHttpContextAccessor _httpContextAccessor;

    // ========== 内部辅助类 ==========

    /// <summary>
    /// 连接元数据内部类
    /// 存储连接的附加信息，不暴露给外部
    /// </summary>
    private class ConnectionMetadata
    {
        /// <summary>
        /// 连接建立的时间
        /// </summary>
        public DateTime ConnectedAt { get; set; }

        /// <summary>
        /// 客户端IP地址
        /// </summary>
        public string? RemoteIp { get; set; }

        /// <summary>
        /// 客户端User-Agent字符串
        /// </summary>
        public string? UserAgent { get; set; }

        /// <summary>
        /// 最后一次活动的时间（用于空闲连接检测）
        /// </summary>
        public DateTime LastActivity { get; set; }
    }

    /// <summary>
    /// 连接统计内部类
    /// 记录连接的消息统计信息
    /// </summary>
    private class ConnectionStats
    {
        /// <summary>
        /// 从此连接发送的消息数量
        /// </summary>
        public long MessagesSent { get; set; }

        /// <summary>
        /// 从此连接接收的消息数量
        /// </summary>
        public long MessagesReceived { get; set; }

        /// <summary>
        /// 从此连接发送的字节数
        /// </summary>
        public long BytesSent { get; set; }

        /// <summary>
        /// 从此连接接收的字节数
        /// </summary>
        public long BytesReceived { get; set; }

        /// <summary>
        /// 最后一次消息时间
        /// </summary>
        public DateTime LastMessageTime { get; set; }
    }

    // ========== 构造函数 ==========

    /// <summary>
    /// ConnectionManager 构造函数
    /// </summary>
    /// <param name="logger">日志记录器</param>
    /// <param name="httpContextAccessor">HTTP上下文访问器（可选）</param>
    public ConnectionManager(
        ILogger<ConnectionManager> logger,
        IHttpContextAccessor httpContextAccessor)
    {
        _logger = logger;
        _httpContextAccessor = httpContextAccessor;
    }

    // ========== 公共接口实现 ==========

    /// <summary>
    /// 添加新连接到管理器
    /// 1. 将连接添加到连接字典
    /// 2. 记录连接元数据
    /// 3. 初始化连接统计
    /// 4. 发送欢迎消息
    /// </summary>
    /// <param name="connectionId">连接ID</param>
    /// <param name="context">连接上下文</param>
    /// <returns>表示异步操作的值任务</returns>
    public async ValueTask AddConnectionAsync(string connectionId, IConnectionContext context)
    {
        try
        {
            // 1. 将连接添加到主字典
            _connections.TryAdd(connectionId, context);

            // 2. 记录连接元数据
            var metadata = new ConnectionMetadata
            {
                ConnectedAt = DateTime.UtcNow,
                RemoteIp = GetClientIp(),
                UserAgent = GetUserAgent(),
                LastActivity = DateTime.UtcNow
            };
            _connectionMetadata.TryAdd(connectionId, metadata);

            // 3. 初始化连接统计
            _connectionStats.TryAdd(connectionId, new ConnectionStats
            {
                LastMessageTime = DateTime.UtcNow
            });

            // 记录日志
            _logger.LogInformation(
                "连接已添加: {ConnectionId}, IP: {RemoteIp}, 总数: {Total}",
                connectionId, metadata.RemoteIp, _connections.Count);

            // 4. 发送欢迎消息给新连接
            var welcomeMessage = new WebSocketMessage
            {
                Type = "system",
                Data = $"已连接到服务器。连接ID: {connectionId}",
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            await context.SendAsync(welcomeMessage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "添加连接时出错: {ConnectionId}", connectionId);
            throw;
        }
    }

    /// <summary>
    /// 从管理器移除连接
    /// 1. 从连接字典移除
    /// 2. 从用户连接映射中移除
    /// 3. 清理元数据和统计
    /// </summary>
    /// <param name="connectionId">要移除的连接ID</param>
    /// <returns>表示异步操作的值任务</returns>
    public ValueTask RemoveConnectionAsync(string connectionId)
    {
        try
        {
            // 从连接字典中移除
            if (_connections.TryRemove(connectionId, out var context))
            {
                // 从用户连接映射中移除
                if (context.UserId != null)
                {
                    RemoveUserConnection(context.UserId, connectionId);
                }

                // 清理元数据和统计
                _connectionMetadata.TryRemove(connectionId, out _);
                _connectionStats.TryRemove(connectionId, out _);

                // 记录日志
                _logger.LogInformation(
                    "连接已移除: {ConnectionId}, 总数: {Total}",
                    connectionId, _connections.Count);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "移除连接时出错: {ConnectionId}", connectionId);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 处理从连接收到的消息
    /// 1. 更新总消息计数
    /// 2. 更新连接活动时间
    /// 3. 更新连接统计信息
    /// </summary>
    /// <param name="connectionId">发送消息的连接ID</param>
    /// <param name="message">收到的消息</param>
    /// <returns>表示异步操作的值任务</returns>
    public ValueTask HandleMessageAsync(string connectionId, WebSocketMessage message)
    {
        try
        {
            // 1. 原子递增总消息计数
            Interlocked.Increment(ref _totalMessages);

            // 2. 更新连接的最后活动时间
            if (_connectionMetadata.TryGetValue(connectionId, out var metadata))
            {
                metadata.LastActivity = DateTime.UtcNow;
            }

            // 3. 更新连接统计信息
            if (_connectionStats.TryGetValue(connectionId, out var stats))
            {
                stats.MessagesReceived++;
                stats.LastMessageTime = DateTime.UtcNow;
                if (message.Data != null)
                {
                    // 计算消息的字节数（UTF-8编码）
                    stats.BytesReceived += System.Text.Encoding.UTF8.GetByteCount(message.Data);
                }
            }

            // 记录调试日志
            _logger.LogDebug("收到来自 {ConnectionId} 的消息: {MessageType}",
                connectionId, message.Type);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理消息时出错，连接: {ConnectionId}", connectionId);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 向所有连接发送消息（广播给所有人）
    /// 遍历所有连接，向每个连接发送消息
    /// </summary>
    /// <param name="message">要发送的消息</param>
    /// <returns>发送成功的连接数量</returns>
    public async ValueTask<int> SendToAllAsync(WebSocketMessage message)
    {
        var tasks = new List<Task>();
        var sentCount = 0;

        // 遍历所有连接
        foreach (var connection in _connections.Values)
        {
            try
            {
                // 发送消息并添加到任务列表
                tasks.Add(connection.SendAsync(message).AsTask());
                sentCount++;

                // 更新发送统计
                if (_connectionStats.TryGetValue(connection.ConnectionId, out var stats))
                {
                    stats.MessagesSent++;
                    if (message.Data != null)
                    {
                        stats.BytesSent += System.Text.Encoding.UTF8.GetByteCount(message.Data);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "发送消息到 {ConnectionId} 时出错", connection.ConnectionId);
            }
        }

        // 等待所有发送任务完成
        try
        {
            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SendToAllAsync 执行时出错");
        }

        _logger.LogDebug("SendToAllAsync 已发送到 {Count} 个连接", sentCount);
        return sentCount;
    }

    /// <summary>
    /// 向特定用户的所有连接发送消息（私聊功能）
    /// 支持用户多设备同时在线
    /// </summary>
    /// <param name="userId">目标用户ID</param>
    /// <param name="message">要发送的消息</param>
    /// <returns>发送成功的连接数量</returns>
    public async ValueTask<int> SendToUserAsync(string userId, WebSocketMessage message)
    {
        // 参数验证
        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("SendToUserAsync 调用时 userId 为空");
            return 0;
        }

        var tasks = new List<Task>();
        var sentCount = 0;

        // 1. 首先尝试从用户连接映射中获取
        if (_userConnections.TryGetValue(userId, out var connectionIds))
        {
            // 遍历用户的所有连接
            foreach (var connectionId in connectionIds)
            {
                if (_connections.TryGetValue(connectionId, out var connection))
                {
                    try
                    {
                        tasks.Add(connection.SendAsync(message).AsTask());
                        sentCount++;

                        // 更新统计
                        if (_connectionStats.TryGetValue(connectionId, out var stats))
                        {
                            stats.MessagesSent++;
                            if (message.Data != null)
                            {
                                stats.BytesSent += System.Text.Encoding.UTF8.GetByteCount(message.Data);
                            }
                        }

                        _logger.LogDebug("正在向用户 {UserId} 的连接 {ConnectionId} 发送私聊消息",
                            userId, connectionId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "向用户 {UserId} 的连接 {ConnectionId} 发送私聊消息时出错",
                            userId, connectionId);
                    }
                }
            }
        }
        else
        {
            // 2. 如果用户连接映射中没有，遍历所有连接查找
            _logger.LogWarning("用户 {UserId} 在连接映射中未找到，正在搜索所有连接", userId);

            foreach (var (connectionId, connection) in _connections)
            {
                if (connection.UserId == userId)
                {
                    try
                    {
                        tasks.Add(connection.SendAsync(message).AsTask());
                        sentCount++;

                        // 更新统计
                        if (_connectionStats.TryGetValue(connectionId, out var stats))
                        {
                            stats.MessagesSent++;
                            if (message.Data != null)
                            {
                                stats.BytesSent += System.Text.Encoding.UTF8.GetByteCount(message.Data);
                            }
                        }

                        _logger.LogDebug("找到并正在向用户 {UserId} 的连接 {ConnectionId} 发送消息",
                            userId, connectionId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "向用户 {UserId} 的连接 {ConnectionId} 发送消息时出错",
                            userId, connectionId);
                    }
                }
            }
        }

        // 等待所有发送任务完成
        if (tasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasks);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SendToUserAsync 执行时出错，用户: {UserId}", userId);
            }
        }

        // 记录结果
        if (sentCount == 0)
        {
            _logger.LogWarning("用户 {UserId} 没有活跃连接", userId);
        }
        else
        {
            _logger.LogInformation("私聊消息已发送给用户 {UserId}, {Count} 个连接",
                userId, sentCount);
        }

        return sentCount;
    }

    /// <summary>
    /// 广播消息到所有连接，可以排除特定连接
    /// 通常用于群聊功能，排除发送者自己
    /// </summary>
    /// <param name="message">要广播的消息</param>
    /// <param name="excludeConnectionId">要排除的连接ID（通常为发送者）</param>
    /// <returns>发送成功的连接数量</returns>
    public async ValueTask<int> BroadcastAsync(WebSocketMessage message, string? excludeConnectionId = null)
    {
        var tasks = new List<Task>();
        var sentCount = 0;

        // 遍历所有连接
        foreach (var (connectionId, connection) in _connections)
        {
            // 排除指定连接（通常是发送者）
            if (!string.IsNullOrEmpty(excludeConnectionId) && connectionId == excludeConnectionId)
                continue;

            try
            {
                tasks.Add(connection.SendAsync(message).AsTask());
                sentCount++;

                // 更新统计
                if (_connectionStats.TryGetValue(connectionId, out var stats))
                {
                    stats.MessagesSent++;
                    if (message.Data != null)
                    {
                        stats.BytesSent += System.Text.Encoding.UTF8.GetByteCount(message.Data);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "广播消息到 {ConnectionId} 时出错", connectionId);
            }
        }

        // 等待所有发送任务完成
        if (tasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(tasks);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "BroadcastAsync 执行时出错");
            }
        }

        _logger.LogDebug("广播已发送到 {Count} 个连接, 排除: {Excluded}",
            sentCount, excludeConnectionId ?? "无");
        return sentCount;
    }

    /// <summary>
    /// 添加用户连接映射
    /// 将用户ID与连接ID关联，支持用户多设备登录
    /// </summary>
    /// <param name="userId">用户ID</param>
    /// <param name="connectionId">连接ID</param>
    public void AddUserConnection(string userId, string connectionId)
    {
        // 参数验证
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(connectionId))
        {
            _logger.LogWarning("AddUserConnection 调用时 userId 或 connectionId 为空");
            return;
        }

        try
        {
            // 添加到用户连接映射字典
            var connections = _userConnections.AddOrUpdate(userId,
                // 如果用户不存在，创建新的HashSet
                _ => new HashSet<string> { connectionId },
                // 如果用户已存在，添加到现有HashSet
                (_, existingConnections) =>
                {
                    existingConnections.Add(connectionId);
                    return existingConnections;
                });

            // 更新连接上下文的UserId
            if (_connections.TryGetValue(connectionId, out var connection))
            {
                connection.UserId = userId;
            }

            _logger.LogInformation(
                "用户 {UserId} 已连接, 连接ID: {ConnectionId}, 该用户总连接数: {Count}",
                userId, connectionId, connections.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "添加用户连接映射时出错: {UserId} -> {ConnectionId}",
                userId, connectionId);
        }
    }

    /// <summary>
    /// 移除用户连接映射
    /// 当连接断开时，从用户连接映射中移除
    /// </summary>
    /// <param name="userId">用户ID</param>
    /// <param name="connectionId">连接ID</param>
    public void RemoveUserConnection(string userId, string connectionId)
    {
        // 参数验证
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(connectionId))
            return;

        try
        {
            // 从用户连接映射中移除
            if (_userConnections.TryGetValue(userId, out var connections))
            {
                connections.Remove(connectionId);

                // 如果用户没有更多连接，从映射字典中移除用户
                if (connections.Count == 0)
                {
                    _userConnections.TryRemove(userId, out _);
                    _logger.LogInformation("用户 {UserId} 已无连接，已从映射中移除", userId);
                }
                else
                {
                    _logger.LogDebug("从用户 {UserId} 移除连接 {ConnectionId}, 剩余连接: {Count}",
                        connectionId, userId, connections.Count);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "移除用户连接映射时出错: {UserId} -> {ConnectionId}",
                userId, connectionId);
        }
    }

    /// <summary>
    /// 主动断开指定连接
    /// 用于管理界面或服务器主动断开连接
    /// </summary>
    /// <param name="connectionId">要断开的连接ID</param>
    /// <returns>是否成功断开</returns>
    public async ValueTask<bool> DisconnectAsync(string connectionId)
    {
        // 参数验证
        if (string.IsNullOrEmpty(connectionId))
            return false;

        try
        {
            // 查找连接
            if (_connections.TryGetValue(connectionId, out var connection))
            {
                // 1. 关闭WebSocket连接
                await connection.CloseAsync();

                // 2. 从连接管理器移除
                await RemoveConnectionAsync(connectionId);

                _logger.LogInformation("已手动断开连接: {ConnectionId}", connectionId);
                return true;
            }

            _logger.LogWarning("未找到要断开的连接: {ConnectionId}", connectionId);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "断开连接时出错: {ConnectionId}", connectionId);
            return false;
        }
    }

    /// <summary>
    /// 断开特定用户的所有连接
    /// 用于用户被踢出或注销等场景
    /// </summary>
    /// <param name="userId">要断开的用户ID</param>
    /// <returns>成功断开的连接数量</returns>
    public async ValueTask<int> DisconnectUserAsync(string userId)
    {
        if (string.IsNullOrEmpty(userId))
            return 0;

        try
        {
            var disconnectedCount = 0;

            if (_userConnections.TryGetValue(userId, out var connectionIds))
            {
                // 方案1：使用异步遍历（顺序执行）
                foreach (var connectionId in connectionIds.ToList())
                {
                    if (await DisconnectAsync(connectionId))
                    {
                        disconnectedCount++;
                    }
                }

                // 或者方案2：并行执行（需要处理并发问题）
                // var tasks = connectionIds.Select(async connectionId =>
                // {
                //     return await DisconnectAsync(connectionId);
                // }).ToList();
                // 
                // var results = await Task.WhenAll(tasks);
                // disconnectedCount = results.Count(r => r);
            }

            _logger.LogInformation("已断开用户 {UserId} 的 {Count} 个连接",
                userId, disconnectedCount);
            return disconnectedCount;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "断开用户连接时出错: {UserId}", userId);
            return 0;
        }
    }

    /// <summary>
    /// 获取当前活跃连接数量
    /// </summary>
    /// <returns>连接数量</returns>
    public int GetConnectionCount() => _connections.Count;

    /// <summary>
    /// 获取服务器接收到的总消息数
    /// </summary>
    /// <returns>总消息数</returns>
    public long GetTotalMessages() => Interlocked.Read(ref _totalMessages);

    /// <summary>
    /// 获取所有在线用户的ID列表
    /// 按字母顺序排序
    /// </summary>
    /// <returns>在线用户ID的枚举</returns>
    public IEnumerable<string> GetOnlineUsers()
    {
        return _userConnections.Keys.OrderBy(x => x);
    }

    /// <summary>
    /// 获取所有连接的详细信息
    /// 包括连接ID、用户ID、IP地址、连接时间、统计信息等
    /// </summary>
    /// <returns>连接信息枚举</returns>
    public IEnumerable<ConnectionUserInfo> GetAllConnections()
    {
        foreach (var (connectionId, context) in _connections)
        {
            // 确保获取到元数据和统计信息
            if (_connectionMetadata.TryGetValue(connectionId, out var metadata) &&
                _connectionStats.TryGetValue(connectionId, out var stats))
            {
                yield return new ConnectionUserInfo
                {
                    ConnectionId = connectionId,
                    UserId = context.UserId,
                    UserName = context.UserName,
                    ConnectedAt = metadata.ConnectedAt,
                    RemoteIp = metadata.RemoteIp,
                    UserAgent = metadata.UserAgent,
                    Status = "connected",
                    MessagesSent = stats.MessagesSent,
                    MessagesReceived = stats.MessagesReceived
                };
            }
        }
    }

    /// <summary>
    /// 获取特定用户的所有连接信息
    /// </summary>
    /// <param name="userId">用户ID</param>
    /// <returns>该用户的连接信息枚举</returns>
    public IEnumerable<ConnectionUserInfo> GetUserConnections(string userId)
    {
        // 参数验证
        if (string.IsNullOrEmpty(userId))
            return Enumerable.Empty<ConnectionUserInfo>();

        var connections = new List<ConnectionUserInfo>();

        // 从用户连接映射中获取用户的连接ID
        if (_userConnections.TryGetValue(userId, out var connectionIds))
        {
            foreach (var connectionId in connectionIds)
            {
                // 获取连接的详细信息
                if (_connections.TryGetValue(connectionId, out var context) &&
                    _connectionMetadata.TryGetValue(connectionId, out var metadata) &&
                    _connectionStats.TryGetValue(connectionId, out var stats))
                {
                    connections.Add(new ConnectionUserInfo
                    {
                        ConnectionId = connectionId,
                        UserId = context.UserId,
                        UserName = context.UserName,
                        ConnectedAt = metadata.ConnectedAt,
                        RemoteIp = metadata.RemoteIp,
                        UserAgent = metadata.UserAgent,
                        Status = "connected",
                        MessagesSent = stats.MessagesSent,
                        MessagesReceived = stats.MessagesReceived
                    });
                }
            }
        }

        return connections;
    }

    /// <summary>
    /// 获取服务器统计信息
    /// 包括连接统计、用户统计、消息统计等
    /// </summary>
    /// <returns>统计信息对象</returns>
    public object GetStatistics()
    {
        var allConnections = GetAllConnections().ToList();
        var onlineUsers = GetOnlineUsers().ToList();

        // 计算各种统计
        var totalBytesSent = _connectionStats.Values.Sum(s => s.BytesSent);
        var totalBytesReceived = _connectionStats.Values.Sum(s => s.BytesReceived);
        var totalMessagesSent = _connectionStats.Values.Sum(s => s.MessagesSent);
        var totalMessagesReceived = _connectionStats.Values.Sum(s => s.MessagesReceived);

        return new
        {
            Connections = new
            {
                Total = allConnections.Count,
                WithUserId = allConnections.Count(c => !string.IsNullOrEmpty(c.UserId)),
                Anonymous = allConnections.Count(c => string.IsNullOrEmpty(c.UserId)),
                AverageDurationSeconds = allConnections.Any()
                    ? allConnections.Average(c => c.Duration.TotalSeconds)
                    : 0
            },
            Users = new
            {
                Online = onlineUsers.Count,
                AverageConnectionsPerUser = onlineUsers.Any()
                    ? (double)allConnections.Count / onlineUsers.Count
                    : 0
            },
            Messages = new
            {
                Total = GetTotalMessages(),
                Sent = totalMessagesSent,
                Received = totalMessagesReceived,
                BytesSent = totalBytesSent,
                BytesReceived = totalBytesReceived
            },
            Timestamp = DateTime.UtcNow
        };
    }

    /// <summary>
    /// 清理空闲连接
    /// 用于定期清理长时间无活动的连接
    /// </summary>
    /// <param name="idleTimeout">空闲超时时间</param>
    /// <returns>清理的连接数量</returns>
    public async ValueTask<int> CleanupIdleConnections(TimeSpan idleTimeout)
    {
        var cutoffTime = DateTime.UtcNow - idleTimeout;
        var cleanupCount = 0;

        // 遍历所有连接的元数据
        foreach (var (connectionId, metadata) in _connectionMetadata)
        {
            // 如果连接的最后活动时间早于截止时间，清理该连接
            if (metadata.LastActivity < cutoffTime)
            {
                if (await DisconnectAsync(connectionId))
                {
                    cleanupCount++;
                }
            }
        }

        // 记录清理结果
        if (cleanupCount > 0)
        {
            _logger.LogInformation("已清理 {Count} 个空闲连接 (超时: {Timeout})",
                cleanupCount, idleTimeout);
        }

        return cleanupCount;
    }

    // ========== 私有辅助方法 ==========

    /// <summary>
    /// 获取客户端IP地址
    /// 支持代理头 X-Forwarded-For
    /// </summary>
    /// <returns>客户端IP地址，如果获取失败返回"unknown"</returns>
    private string? GetClientIp()
    {
        try
        {
            var httpContext = _httpContextAccessor?.HttpContext;
            if (httpContext == null)
                return "unknown";

            // 优先使用 Forwarded / X-Forwarded-For / X-Real-IP
            var forwardedHeader = httpContext.Request.Headers["Forwarded"].FirstOrDefault();
            if (!string.IsNullOrEmpty(forwardedHeader))
            {
                // 解析 RFC 7239 style: for=...
                var parts = forwardedHeader.Split(',', StringSplitOptions.RemoveEmptyEntries);
                foreach (var p in parts)
                {
                    var segs = p.Split(';', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var seg in segs)
                    {
                        var s = seg.Trim();
                        if (s.StartsWith("for=", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = s.Substring(4).Trim().Trim('"');
                            if (IPAddress.TryParse(val, out var ipf))
                                return ipf.IsIPv4MappedToIPv6 ? ipf.MapToIPv4().ToString() : ipf.ToString();
                        }
                    }
                }
            }

            var xff = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
            if (!string.IsNullOrEmpty(xff))
            {
                var first = xff.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).FirstOrDefault();
                if (!string.IsNullOrEmpty(first) && IPAddress.TryParse(first, out var ipXff))
                    return ipXff.IsIPv4MappedToIPv6 ? ipXff.MapToIPv4().ToString() : ipXff.ToString();
            }

            var xreal = httpContext.Request.Headers["X-Real-IP"].FirstOrDefault();
            if (!string.IsNullOrEmpty(xreal) && IPAddress.TryParse(xreal.Trim(), out var ipReal))
                return ipReal.IsIPv4MappedToIPv6 ? ipReal.MapToIPv4().ToString() : ipReal.ToString();

            // 回退到 Connection.RemoteIpAddress（当 UseForwardedHeaders 生效时会是客户端真实 IP）
            var remoteIp = httpContext.Connection.RemoteIpAddress;
            if (remoteIp != null)
            {
                if (remoteIp.IsIPv4MappedToIPv6)
                    remoteIp = remoteIp.MapToIPv4();
                var ipStr = remoteIp.ToString();

                // 调试提示：如果你看到的 IP 是 docker 网关（如 172.17.0.1），说明要把该地址设为 TRUSTED_PROXIES
                if (ipStr.StartsWith("172.17.") || ipStr == "127.0.0.1")
                {
                    _logger.LogDebug("GetClientIp 回退到 RemoteIpAddress: {RemoteIp}. 如果这是反向代理，请把该地址加入 TRUSTED_PROXIES 环境变量以信任其转发的头。", ipStr);
                }

                return ipStr;
            }

            return "unknown";
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "GetClientIp 解析失败");
            return "unknown";
        }
    }

    /// <summary>
    /// 获取客户端User-Agent字符串
    /// </summary>
    /// <returns>User-Agent字符串，如果获取失败返回null</returns>
    private string? GetUserAgent()
    {
        try
        {
            var httpContext = _httpContextAccessor?.HttpContext;
            if (httpContext == null)
                return null;

            return httpContext.Request.Headers["User-Agent"].FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private List<string> GetCandidateClientIps(HttpContext httpContext)
    {
        var ips = new List<string>();

        // 1. X-Real-IP
        var realIp = httpContext.Request.Headers["X-Real-IP"].FirstOrDefault();
        if (!string.IsNullOrEmpty(realIp))
            ips.Add(realIp);

        // 2. X-Forwarded-For
        var forwardedFor = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrEmpty(forwardedFor))
        {
            ips.AddRange(forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(ip => ip.Trim()));
        }

        // 3. 直接连接 IP
        var remoteIp = httpContext.Connection.RemoteIpAddress;
        if (remoteIp != null)
        {
            // 处理 IPv6 映射的 IPv4
            if (remoteIp.IsIPv4MappedToIPv6)
            {
                remoteIp = remoteIp.MapToIPv4();
            }
            ips.Add(remoteIp.ToString());
        }

        return ips;
    }
}