// PushServer.Api/Utils/DockerNetworkHelper.cs
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PushServer.Api.Utils;

/// <summary>
/// Docker 网络工具类
/// 用于在 Docker 容器环境中正确获取客户端 IP
/// </summary>
public static class DockerNetworkHelper
{
    private static readonly HashSet<string> InternalNetworks = new HashSet<string>
    {
        "10.0.0.0/8",
        "172.16.0.0/12",
        "192.168.0.0/16",
        "172.17.0.0/16",  // Docker 默认网桥
        "127.0.0.0/8",
        "::1/128",
        "fc00::/7",        // IPv6 唯一本地地址
        "fe80::/10"        // IPv6 链路本地地址
    };

    private static readonly List<IPNetwork> InternalIpNetworks;

    static DockerNetworkHelper()
    {
        InternalIpNetworks = new List<IPNetwork>();
        foreach (var network in InternalNetworks)
        {
            if (IPNetwork.TryParse(network, out var ipNetwork))
            {
                InternalIpNetworks.Add(ipNetwork);
            }
        }
    }

    /// <summary>
    /// 获取真实客户端 IP（Docker 环境优化版）
    /// </summary>
    public static string GetClientIp(HttpContext? httpContext)
    {
        if (httpContext == null)
            return "unknown";

        // 1. 检查是否在 Docker 容器中
        var isInDocker = IsRunningInDocker();

        // 2. 获取可能的客户端 IP 列表
        var candidateIps = GetCandidateClientIps(httpContext);

        // 3. 选择最合适的 IP
        return SelectBestClientIp(candidateIps, isInDocker);
    }

    /// <summary>
    /// 判断是否运行在 Docker 容器中
    /// </summary>
    public static bool IsRunningInDocker()
    {
        try
        {
            // 方法1：检查 /.dockerenv 文件
            if (File.Exists("/.dockerenv"))
                return true;

            // 方法2：检查 cgroup
            if (File.Exists("/proc/self/cgroup"))
            {
                var cgroupContent = File.ReadAllText("/proc/self/cgroup");
                if (cgroupContent.Contains("docker"))
                    return true;
            }

            // 方法3：检查环境变量
            var dockerEnv = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER");
            if (!string.IsNullOrEmpty(dockerEnv) &&
                bool.TryParse(dockerEnv, out var inContainer) && inContainer)
                return true;
        }
        catch
        {
            // 忽略所有错误
        }

        return false;
    }

    /// <summary>
    /// 获取候选客户端 IP 列表
    /// </summary>
    private static List<string> GetCandidateClientIps(HttpContext httpContext)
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
            ips.AddRange(forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                     .Select(ip => ip.Trim()));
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

    /// <summary>
    /// 选择最佳客户端 IP
    /// </summary>
    private static string SelectBestClientIp(List<string> candidateIps, bool isInDocker)
    {
        if (candidateIps.Count == 0)
            return "unknown";

        // 1. 清理和验证所有 IP
        var cleanedIps = candidateIps.Select(CleanIpAddress)
                                     .Where(ip => !string.IsNullOrEmpty(ip) && ip != "unknown")
                                     .ToList();

        if (cleanedIps.Count == 0)
            return "unknown";

        // 2. 在 Docker 环境中，优先选择非内部 IP
        if (isInDocker)
        {
            var externalIps = cleanedIps.Where(ip => !IsInternalIp(ip)).ToList();
            if (externalIps.Count > 0)
                return externalIps.First();

            // 如果没有外部 IP，尝试获取 Docker 主机 IP
            var dockerHostIp = GetDockerHostIp();
            if (!string.IsNullOrEmpty(dockerHostIp))
                return dockerHostIp;
        }

        //3.返回第一个有效的 IP
        return cleanedIps.First();
    }

    /// <summary>
    /// 清理 IP 地址
    /// </summary>
    private static string CleanIpAddress(string ip)
    {
        if (string.IsNullOrEmpty(ip))
            return string.Empty;

        ip = ip.Trim();

        // 移除 IPv6 映射前缀
        if (ip.StartsWith("::ffff:"))
            ip = ip.Substring(7);

        // 移除 IPv6 括号
        if (ip.StartsWith("[") && ip.EndsWith("]"))
            ip = ip.Substring(1, ip.Length - 2);

        // 验证 IP 地址格式
        if (IPAddress.TryParse(ip, out var ipAddress))
        {
            return ipAddress.ToString();
        }

        return string.Empty;
    }

    /// <summary>
    /// 判断是否为内部 IP
    /// </summary>
    private static bool IsInternalIp(string ip)
    {
        if (string.IsNullOrEmpty(ip) || !IPAddress.TryParse(ip, out var ipAddress))
            return false;

        foreach (var network in InternalIpNetworks)
        {
            if (network.Contains(ipAddress))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 获取 Docker 主机 IP
    /// </summary>
    private static string? GetDockerHostIp()
    {
        try
        {
            // 尝试多种方法获取 Docker 主机 IP
            var methods = new Func<string?>[]
            {
                GetDockerHostIpFromEnv,
                GetDockerHostIpFromDns,
                GetDockerHostIpFromGateway,
                GetDockerHostIpFromInterface
            };

            foreach (var method in methods)
            {
                var ip = method();
                if (!string.IsNullOrEmpty(ip))
                    return ip;
            }
        }
        catch
        {
            // 忽略错误
        }

        return null;
    }

    private static string? GetDockerHostIpFromEnv()
    {
        return Environment.GetEnvironmentVariable("DOCKER_HOST_IP") ??
               Environment.GetEnvironmentVariable("HOST_IP");
    }

    private static string? GetDockerHostIpFromDns()
    {
        try
        {
            var hostnames = new[] { "host.docker.internal", "gateway.docker.internal" };

            foreach (var hostname in hostnames)
            {
                var addresses = Dns.GetHostAddresses(hostname);
                if (addresses.Length > 0)
                    return addresses[0].ToString();
            }
        }
        catch
        {
            // 忽略 DNS 解析错误
        }

        return null;
    }

    private static string? GetDockerHostIpFromGateway()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // 在 Linux 容器中获取默认网关
                using var process = new System.Diagnostics.Process();
                process.StartInfo.FileName = "sh";
                process.StartInfo.Arguments = "-c \"ip route | awk '/default/ {print $3}'\"";
                process.StartInfo.RedirectStandardOutput = true;
                process.StartInfo.UseShellExecute = false;
                process.StartInfo.CreateNoWindow = true;

                process.Start();
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(1000);

                if (!string.IsNullOrEmpty(output))
                {
                    var ip = output.Trim();
                    if (IPAddress.TryParse(ip, out _))
                        return ip;
                }
            }
        }
        catch
        {
            // 忽略错误
        }

        return null;
    }

    private static string? GetDockerHostIpFromInterface()
    {
        try
        {
            // 获取第一个非回环、非内部的网络接口
            var networkInterfaces = NetworkInterface.GetAllNetworkInterfaces();

            foreach (var ni in networkInterfaces)
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                var properties = ni.GetIPProperties();
                var unicastAddresses = properties.UnicastAddresses;

                foreach (var addr in unicastAddresses)
                {
                    var ip = addr.Address;

                    // 跳过 IPv6（除非是 IPv4 映射的）
                    if (ip.AddressFamily == AddressFamily.InterNetworkV6 &&
                        !ip.IsIPv4MappedToIPv6)
                        continue;

                    var ipString = ip.ToString();

                    // 跳过内部 IP
                    if (!IsInternalIp(ipString))
                        return ipString;
                }
            }
        }
        catch
        {
            // 忽略错误
        }

        return null;
    }
}