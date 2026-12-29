using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Ae.Dns.Client;
using Ae.Dns.Protocol;
using Ae.Dns.Protocol.Records;
using OpenTrace.Infrastructure;

namespace OpenTrace.Services
{
    /// <summary>
    /// DNS 解析服务，支持系统 DNS、DoH 和传统 UDP DNS
    /// </summary>
    public class DnsResolverService
    {
        private static readonly TimeSpan DnsQueryTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// 解析主机名到 IP 地址数组
        /// </summary>
        /// <param name="host">要解析的主机名</param>
        /// <param name="resolver">解析器配置（"system"、DoH URL 或 IP 地址）</param>
        /// <returns>解析到的 IP 地址数组</returns>
        public IPAddress[] ResolveHost(string host, string resolver)
        {
            string normalizedResolver = resolver?.Trim();
            if (string.IsNullOrEmpty(normalizedResolver) || normalizedResolver == "system")
            {
                // 使用系统解析
                return Dns.GetHostAddresses(host);
            }
            else if (normalizedResolver.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // 使用DoH
                return ResolveWithDoH(host, normalizedResolver);
            }
            else
            {
                // 使用传统 DNS
                return ResolveWithUdp(host, normalizedResolver);
            }
        }

        private IPAddress[] ResolveWithDoH(string host, string resolver)
        {
            Uri uri = new Uri(resolver);
            Uri baseAddress = new Uri(uri.GetLeftPart(UriPartial.Authority));
            string pathAndQuery = uri.PathAndQuery;
            if (string.IsNullOrEmpty(pathAndQuery) || pathAndQuery == "/")
            {
                pathAndQuery = "/dns-query";
            }

            var options = new DnsHttpClientOptions
            {
                Path = pathAndQuery
            };

            using (var httpClient = new System.Net.Http.HttpClient
            {
                BaseAddress = baseAddress,
                Timeout = DnsQueryTimeout
            })
            using (IDnsClient dnsClient = new DnsHttpClient(options, httpClient))
            {
                return QueryAddresses(dnsClient, host);
            }
        }

        private IPAddress[] ResolveWithUdp(string host, string resolver)
        {
            using (IDnsClient dnsClient = new DnsUdpClient(IPAddress.Parse(resolver)))
            {
                return QueryAddresses(dnsClient, host);
            }
        }

        private IPAddress[] QueryAddresses(IDnsClient dnsClient, string host)
        {
            using (var cts = new CancellationTokenSource())
            {
                return QueryAddressesAsync(dnsClient, host, cts).GetAwaiter().GetResult();
            }
        }

        private async Task<IPAddress[]> QueryAddressesAsync(
            IDnsClient dnsClient,
            string host,
            CancellationTokenSource cts)
        {
            CancellationToken cancellationToken = cts.Token;

            // 并发查询 A 和 AAAA 记录，单族失败或超时不影响另一族结果
            Task<(DnsMessage Result, Exception Error)> aTask =
                Task.Run(() => QueryRecordAsync(dnsClient, host, Ae.Dns.Protocol.Enums.DnsQueryType.A, cancellationToken));
            Task<(DnsMessage Result, Exception Error)> aaaaTask =
                Task.Run(() => QueryRecordAsync(dnsClient, host, Ae.Dns.Protocol.Enums.DnsQueryType.AAAA, cancellationToken));

            Task allTask = Task.WhenAll(aTask, aaaaTask);
            Task completed = await Task.WhenAny(allTask, Task.Delay(DnsQueryTimeout)).ConfigureAwait(false);
            if (!ReferenceEquals(completed, allTask))
            {
                // Bounded wait guards against Ae.Dns.Client 3.1.0 leaving a pending
                // UDP query unresolved when cancellation races with dictionary insertion.
                cts.Cancel();
                await Task.WhenAny(allTask, Task.Delay(200)).ConfigureAwait(false);
            }

            (DnsMessage Result, Exception Error) aOutcome = aTask.Status == TaskStatus.RanToCompletion
                ? aTask.Result
                : (null, new TimeoutException("DNS A query timed out."));
            (DnsMessage Result, Exception Error) aaaaOutcome = aaaaTask.Status == TaskStatus.RanToCompletion
                ? aaaaTask.Result
                : (null, new TimeoutException("DNS AAAA query timed out."));

            if (aOutcome.Error != null && aaaaOutcome.Error != null)
            {
                ExceptionDispatchInfo.Capture(aOutcome.Error).Throw();
            }

            IPAddress[] addresses = ParseDnsResults(aOutcome.Result, aaaaOutcome.Result);
            if (addresses.Length == 0)
            {
                throw new SocketException();
            }

            return addresses;
        }

        private static async Task<(DnsMessage Result, Exception Error)> QueryRecordAsync(
            IDnsClient dnsClient,
            string host,
            Ae.Dns.Protocol.Enums.DnsQueryType queryType,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                DnsMessage result = await dnsClient
                    .Query(DnsQueryFactory.CreateQuery(host, queryType), cancellationToken)
                    .ConfigureAwait(false);
                return (result, null);
            }
            catch (Exception ex)
            {
                return (null, ex);
            }
        }

        private IPAddress[] ParseDnsResults(DnsMessage aResult, DnsMessage aaaaResult)
        {
            List<IPAddress> addressList = new List<IPAddress>();

            // 处理 A 记录
            if (aResult?.Answers != null)
            {
                foreach (DnsResourceRecord answer in aResult.Answers)
                {
                    if (answer.Type == Ae.Dns.Protocol.Enums.DnsQueryType.A &&
                        answer.Resource is DnsIpAddressResource ipResource)
                    {
                        addressList.Add(ipResource.IPAddress);
                    }
                }
            }

            // 处理 AAAA 记录
            if (aaaaResult?.Answers != null)
            {
                foreach (DnsResourceRecord answer in aaaaResult.Answers)
                {
                    if (answer.Type == Ae.Dns.Protocol.Enums.DnsQueryType.AAAA &&
                        answer.Resource is DnsIpAddressResource ipResource)
                    {
                        addressList.Add(ipResource.IPAddress);
                    }
                }
            }

            return addressList.ToArray();
        }

        /// <summary>
        /// 获取 DNS 解析器列表
        /// </summary>
        /// <returns>解析器列表，包含 Key 和 Text</returns>
        public List<(string Key, string Text)> GetResolverList()
        {
            var resolvers = new List<(string Key, string Text)>();
            
            // 系统 DNS 始终是第一个选项
            resolvers.Add(("system", Properties.Resources.SYSTEM_DNS_RESOLVER));
            
            if (!string.IsNullOrEmpty(UserSettings.customDNSResolvers))
            {
                string resolverConfig = UserSettings.customDNSResolvers.Replace("\r", "");
                foreach (string item in resolverConfig.Split('\n'))
                {
                    string[] parts = item.Split('#');
                    string key = parts[0].Trim();
                    IPAddress resolverIP;
                    bool isValidDoH = Uri.TryCreate(key, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
                    if (key != "" && (isValidDoH || IPAddress.TryParse(key, out resolverIP)))
                    {
                        string text = parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1].Trim() : key;
                        resolvers.Add((key, text));
                    }
                }
            }
            
            return resolvers;
        }
    }
}
