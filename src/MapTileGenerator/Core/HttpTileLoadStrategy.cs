using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MapTileGenerator.Core
{
    public class HttpTileLoadStrategy : ITileLoadStrategy
    {
        static HttpTileLoadStrategy()
        {
            // .NET Framework 默认每个域名只允许 2 个并发连接，会导致 runThreadCount 调到 2 以上时并发数上不去；
            // 这里把并发连接上限调大，使 runThreadCount 真正控制同时下载的瓦片数。
            if (ServicePointManager.DefaultConnectionLimit < 64)
            {
                ServicePointManager.DefaultConnectionLimit = 64;
            }
            ServicePointManager.Expect100Continue = false;
        }

        #region ITileLoadStrategy 成员

        // 复用同一个 HttpClient，避免每个瓦片都 new 一个导致连接泄漏/端口耗尽；超时由每次请求的 CancellationToken 控制
        private static readonly HttpClient _httpClient = new HttpClient() { Timeout = Timeout.InfiniteTimeSpan };

        public Stream GetTile(string url,int timeout)
        {
            if (timeout <= 10)
            {
                timeout = 10;
            }

            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout)))
            {
                try
                {
                    // 使用 ResponseContentRead：在整个响应体下载完成前都受超时控制，
                    // 避免服务端发了响应头后卡住 body 导致 GetStreamAsync 永远不返回
                    using (var response = _httpClient.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token)
                                                     .GetAwaiter().GetResult())
                    {
                        response.EnsureSuccessStatusCode();
                        byte[] bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        return new MemoryStream(bytes);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException(string.Format("下载瓦片超时（{0} 秒）：{1}", timeout, url));
                }
            }
        }

        #endregion
    }
}
