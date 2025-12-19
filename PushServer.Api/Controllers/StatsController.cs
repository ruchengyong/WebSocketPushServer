// PushServer.Api/Controllers/StatsController.cs

using Microsoft.AspNetCore.Mvc;
using PushServer.Core.Services;

namespace PushServer.Api.Controllers;

/// <summary>
/// 统计信息控制器
/// 提供服务器状态、连接统计和健康检查等API
/// </summary>
[ApiController]  // 标记为API控制器，自动处理模型验证和错误响应
[Route("api/stats")]  // 设置控制器基础路由
public class StatsController : ControllerBase
{
    // 连接管理器实例，通过依赖注入获取
    private readonly IConnectionManager _connectionManager;

    /// <summary>
    /// 构造函数，通过依赖注入接收连接管理器
    /// </summary>
    /// <param name="connectionManager">连接管理器实例</param>
    public StatsController(IConnectionManager connectionManager)
    {
        _connectionManager = connectionManager;
    }

    /// <summary>
    /// 获取基本统计信息
    /// GET /api/stats
    /// </summary>
    /// <returns>包含连接数和总消息数的统计信息</returns>
    [HttpGet]
    public IActionResult GetStats()
    {
        // 返回成功的HTTP 200响应，包含统计信息
        return Ok(new
        {
            // 当前活跃连接数量
            connections = _connectionManager.GetConnectionCount(),
            // 服务器接收的总消息数
            totalMessages = _connectionManager.GetTotalMessages(),
            // 响应时间戳
            timestamp = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 获取详细统计信息
    /// GET /api/stats/detailed
    /// </summary>
    /// <returns>包含详细统计信息的响应</returns>
    [HttpGet("detailed")]
    public IActionResult GetDetailedStats()
    {
        // 检查连接管理器是否为具体的ConnectionManager类型
        if (_connectionManager is Services.ConnectionManager cm)
        {
            // 获取详细的统计信息
            var stats = cm.GetStatistics();
            return Ok(stats);
        }

        // 如果不支持详细统计，返回提示信息
        return Ok(new
        {
            message = "详细统计信息不可用",
            timestamp = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 健康检查端点
    /// GET /api/stats/health
    /// </summary>
    /// <returns>服务器健康状态</returns>
    [HttpGet("health")]
    public IActionResult HealthCheck()
    {
        return Ok(new
        {
            status = "healthy",
            timestamp = DateTime.UtcNow
        });
    }

    [HttpGet("ip")]
    public IActionResult GetIp()
    {
        return Ok(new
        {
            // 这是处理后的IP（如果配置正确，应该是真实IP）
            RemoteIpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),

            // 这是原始头信息
            XForwardedFor = HttpContext.Request.Headers["X-Forwarded-For"].ToString(),
            XRealIp = HttpContext.Request.Headers["X-Real-IP"].ToString(),
            Forwarded = HttpContext.Request.Headers["Forwarded"].ToString(),

            // 请求的其他信息
            Scheme = HttpContext.Request.Scheme,
            Host = HttpContext.Request.Host.ToString(),

            // 时间戳
            Timestamp = DateTime.UtcNow
        });
    }
}