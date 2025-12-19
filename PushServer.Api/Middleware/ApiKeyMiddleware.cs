// PushServer.Api/Middleware/ApiKeyMiddleware.cs
using Microsoft.Extensions.Primitives;

namespace PushServer.Api.Middleware;

/// <summary>
/// API密钥验证中间件
/// 用于验证管理API的访问权限
/// </summary>
public class ApiKeyMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IConfiguration _configuration;
    private const string API_KEY_HEADER = "X-API-Key";
    private const string ADMIN_API_KEY_CONFIG = "AdminApi:ApiKey";

    public ApiKeyMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        _configuration = configuration;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // 检查是否是管理API请求
        if (context.Request.Path.StartsWithSegments("/api/admin"))
        {
            // 尝试从请求头获取API密钥
            if (!context.Request.Headers.TryGetValue(API_KEY_HEADER, out StringValues apiKeyHeader))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("缺少API密钥");
                return;
            }

            // 获取配置中的有效API密钥
            var validApiKey = _configuration[ADMIN_API_KEY_CONFIG];

            if (string.IsNullOrEmpty(validApiKey))
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsync("服务器未配置API密钥");
                return;
            }

            // 验证API密钥
            if (!apiKeyHeader.Equals(validApiKey))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync("无效的API密钥");
                return;
            }
        }

        // 验证通过，继续处理请求
        await _next(context);
    }
}