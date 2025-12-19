using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PushServer.Core.Models
{
    /// <summary>
    /// 连接用户信息类
    /// 包含连接的详细信息，用于管理和监控
    /// </summary>
    public class ConnectionUserInfo
    {
        /// <summary>
        /// 连接的唯一标识符（通常是GUID）
        /// </summary>
        public string ConnectionId { get; set; } = string.Empty;

        /// <summary>
        /// 用户标识符（如果已认证）
        /// </summary>
        public string? UserId { get; set; }


        /// <summary>
        /// 用户名称
        /// </summary>
        public string? UserName { get; set; }

        /// <summary>
        /// 连接建立的时间（UTC）
        /// </summary>
        public DateTime ConnectedAt { get; set; }

        /// <summary>
        /// 连接已持续的时间（计算属性）
        /// </summary>
        public TimeSpan Duration => DateTime.UtcNow - ConnectedAt;

        /// <summary>
        /// 客户端的远程IP地址
        /// </summary>
        public string? RemoteIp { get; set; }

        /// <summary>
        /// 客户端的User-Agent字符串
        /// </summary>
        public string? UserAgent { get; set; }

        /// <summary>
        /// 连接状态
        /// </summary>
        public string Status { get; set; } = "connected";

        // ========== 性能统计属性 ==========

        /// <summary>
        /// 从此连接发送的消息数量
        /// </summary>
        public long MessagesSent { get; set; }

        /// <summary>
        /// 从此连接接收的消息数量
        /// </summary>
        public long MessagesReceived { get; set; }

        // ========== 计算属性（便于显示） ==========

        /// <summary>
        /// 格式化后的持续时间（便于显示）
        /// </summary>
        public string FormattedDuration
        {
            get
            {
                if (Duration.TotalHours >= 1)
                    return $"{(int)Duration.TotalHours}h {Duration.Minutes}m";
                if (Duration.TotalMinutes >= 1)
                    return $"{(int)Duration.TotalMinutes}m {Duration.Seconds}s";
                return $"{(int)Duration.TotalSeconds}s";
            }
        }

        /// <summary>
        /// 简短的连接ID（显示前8位）
        /// </summary>
        public string ShortConnectionId =>
            ConnectionId.Length > 8 ? ConnectionId[..8] + "..." : ConnectionId;
    }
}
