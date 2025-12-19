// PushServer.Api/Program.cs

// 引入自定义服务和处理器
using Microsoft.AspNetCore.HttpOverrides;
using PushServer.Api.Handlers;
using PushServer.Api.Middleware;
using PushServer.Api.Services;
using PushServer.Core.Services;
using System.Net;
using IPNetwork = Microsoft.AspNetCore.HttpOverrides.IPNetwork;


// 创建Web应用构建器
var builder = WebApplication.CreateBuilder(args);

// 清除所有日志提供程序
builder.Logging.ClearProviders();

// 添加控制台日志（简化格式）
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "[HH:mm:ss] ";
    options.IncludeScopes = false;
    options.UseUtcTimestamp = false;
});
// 添加 log4net 文件日志
builder.Logging.AddLog4Net("log4net.config");

// 设置默认日志级别
builder.Logging.SetMinimumLevel(LogLevel.Debug);

// ========== 注册服务到依赖注入容器 ==========


builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

    // 生产环境：不要随意 Clear()，应显式配置受信任代理（KnownProxies / KnownNetworks）
    // 这里示例从环境变量读取 TRUSTED_PROXIES（逗号分隔），方便 Docker 部署时注入
    options.KnownProxies.Clear();
    options.KnownNetworks.Clear();

    var trusted = builder.Configuration["ForwardedHeaders"];
    if (!string.IsNullOrEmpty(trusted))
    {
        foreach (var entry in trusted.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (entry.Contains('/'))
                {
                    // CIDR -> 加入 KnownNetworks
                    var parts = entry.Split('/');
                    if (IPAddress.TryParse(parts[0], out var netAddr) && int.TryParse(parts[1], out var prefix))
                    {
                        options.KnownNetworks.Add(new IPNetwork(netAddr, prefix));                        
                    }
                }
                else
                {
                    // 单个 IP -> 加入 KnownProxies
                    if (IPAddress.TryParse(entry, out var proxyAddr))
                    {
                        options.KnownProxies.Add(proxyAddr);
                    }
                }
            }
            catch
            {
                // 忽略解析错误，避免程序启动失败；可在启动后查看日志
            }
        }
    }
});


// 注册连接管理器为单例服务，全局只有一个实例
builder.Services.AddSingleton<IConnectionManager, ConnectionManager>();

// 注册HTTP上下文访问器，用于获取请求上下文信息
builder.Services.AddHttpContextAccessor();

// 注册控制器服务，启用MVC控制器模式
builder.Services.AddControllers();

// 注册API端点探索器，用于生成API文档
builder.Services.AddEndpointsApiExplorer();

// 注册Swagger生成器，提供API文档
builder.Services.AddSwaggerGen();

// 配置跨域资源共享（CORS）策略
builder.Services.AddCors(options =>
{
    // 创建名为"AllowAll"的CORS策略
    options.AddPolicy("AllowAll", policy =>
    {
        // 允许所有来源
        policy.AllowAnyOrigin()
              // 允许所有HTTP方法
              .AllowAnyMethod()
              // 允许所有请求头
              .AllowAnyHeader();
    });
});

// 构建Web应用实例
var app = builder.Build();

app.UseForwardedHeaders();

// ========== 配置HTTP请求处理管道 ==========

// 开发环境配置
if (app.Environment.IsDevelopment())
{
    // 启用Swagger中间件，提供API文档界面
    app.UseSwagger();

    // 启用Swagger UI中间件，显示API文档
    app.UseSwaggerUI();

    // 添加配置
    builder.Configuration.AddJsonFile("appsettings.Development.json", optional: false, reloadOnChange: true);

}
else
{
    // 添加配置
    builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

    // 添加API密钥中间件
    app.UseMiddleware<ApiKeyMiddleware>();  

}

// 启用CORS中间件，使用前面配置的"AllowAll"策略
app.UseCors("AllowAll");

// 启用静态文件服务，用于提供wwwroot目录下的文件
app.UseStaticFiles();

// 启用WebSocket中间件，配置WebSocket选项
app.UseWebSockets(new WebSocketOptions
{
    // 设置心跳间隔为2分钟，保持连接活跃
    KeepAliveInterval = TimeSpan.FromMinutes(2)
});

// ========== 配置端点路由 ==========

// 映射WebSocket端点：/ws
app.Map("/ws", WebSocketHandler.HandleWebSocket);

// 映射所有控制器端点，自动发现Controllers目录下的控制器
app.MapControllers();

// 映射根路径端点，显示简单的欢迎信息
app.MapGet("/", () =>
    "WebSocket推送服务器正在运行。使用 /ws 进行WebSocket连接，/test.html 进行测试。");


// ========== 启动前准备工作 ==========

// 检查并创建wwwroot目录（如果不存在）
var wwwrootPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
if (!Directory.Exists(wwwrootPath))
    Directory.CreateDirectory(wwwrootPath);

// 检查并创建Logs目录（如果不存在）
var logsDir = Path.Combine(Directory.GetCurrentDirectory(), "Logs");
if (!Directory.Exists(logsDir))
    Directory.CreateDirectory(logsDir);

var logger = app.Services.GetRequiredService<ILogger<Program>>();
logger.LogInformation("==========================================");
logger.LogInformation("WebSocket推送服务器启动");
logger.LogInformation($"环境: {app.Environment.EnvironmentName}");
logger.LogInformation($"时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
logger.LogInformation("==========================================");

// 运行Web应用，开始监听请求
app.Run();