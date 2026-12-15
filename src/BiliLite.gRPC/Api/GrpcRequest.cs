using Google.Protobuf;
using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace BiliLite.gRPC.Api
{
    public class GrpcRequest
    {
        /// <summary>
        /// 定位日志中记录的响应字节数
        /// </summary>
        private const int DiagnosticHeadLength = 32;

        private static GrpcRequest _instance;
        public static GrpcRequest Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = new GrpcRequest();
                }
                return _instance;
            }
        }

        /// <summary>
        /// 发送请求
        /// </summary>
        /// <param name="path">路径/URL</param>
        /// <param name="message">请求头</param>
        /// <param name="access_key">access_key</param>
        /// <returns>处理后的byte[]</returns>
        public async Task<GrpcResult> SendMessage(string url, IMessage message, GrpcBiliUserInfo userInfo)
        {
            try
            {
                var httpClient = new HttpClient();

                var grpcHeader = GrpcRequestHeaderFactory.GetGrpcRequestHeader(userInfo.AppKey);

                foreach (var headerItem in grpcHeader.GetHeaders(userInfo))
                {
                    httpClient.DefaultRequestHeaders.Add(headerItem.Key, headerItem.Value);
                }

                //httpClient.DefaultRequestVersion = new Version(1, 1);

                var messageBytes = message.ToByteArray();
                //校验用?第五位为数组长度
                var stateBytes = new byte[] { 0, 0, 0, 0, (byte)messageBytes.Length };
                //合并两个字节数组
                byte[] bodyBytes = new byte[5 + messageBytes.Length];
                stateBytes.CopyTo(bodyBytes, 0);
                messageBytes.CopyTo(bodyBytes, 5);

                ByteArrayContent byteArrayContent = new ByteArrayContent(bodyBytes);
                byteArrayContent.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
                byteArrayContent.Headers.ContentLength = bodyBytes.Length;
                var response = await httpClient.PostAsync(url, byteArrayContent);
                var data = await response.Content.ReadAsByteArrayAsync();

                // 定位日志用：记录响应元信息与原始字节头部，便于判断服务端返回的是不是 protobuf
                var grpcResult = new GrpcResult()
                {
                    statusCode = (int)response.StatusCode,
                    contentType = ReadHeader(response, "Content-Type"),
                    grpcStatus = ReadHeader(response, "grpc-status"),
                    grpcEncoding = ReadHeader(response, "grpc-encoding"),
                    biliStatusCode = ReadHeader(response, "bili-status-code"),
                    dataLength = data.Length,
                    frameFlag = data.Length > 0 ? data[0] : -1,
                    frameLength = data.Length >= 5
                        ? (long)(((uint)data[1] << 24) | ((uint)data[2] << 16) | ((uint)data[3] << 8) | data[4])
                        : -1,
                    headHex = ToHex(data, 0, Math.Min(DiagnosticHeadLength, data.Length)),
                    headText = ToText(data, 0, Math.Min(DiagnosticHeadLength, data.Length)),
                };

                if (data.Length > 5)
                {
                    grpcResult.code = 0;
                    grpcResult.status = true;
                    grpcResult.message = "请求成功";
                    grpcResult.results = data.Skip(5).ToArray();
                }
                else
                {
                    grpcResult.code = -102;
                    grpcResult.status = false;
                    grpcResult.message = "请求失败,没有数据返回";
                }
                return grpcResult;
            }

            catch (Exception ex)
            {
                return new GrpcResult()
                {
                    code = ex.HResult,
                    status = false,
                    message = "发送gRPC请求失败" + ex.Message
                };
            }
        }

        private static string ReadHeader(HttpResponseMessage response, string name)
        {
            try
            {
                if (response.Headers.TryGetValues(name, out var values))
                {
                    return string.Join("|", values);
                }
                if (response.Content != null && response.Content.Headers.TryGetValues(name, out values))
                {
                    return string.Join("|", values);
                }
            }
            catch
            {
                // 定位日志不允许影响正常请求
            }
            return "";
        }

        private static string ToHex(byte[] data, int offset, int count)
        {
            if (data == null || count <= 0) return "";
            return BitConverter.ToString(data, offset, count).Replace("-", " ");
        }

        private static string ToText(byte[] data, int offset, int count)
        {
            if (data == null || count <= 0) return "";
            var builder = new StringBuilder(count);
            for (var i = offset; i < offset + count; i++)
            {
                var b = data[i];
                builder.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
            }
            return builder.ToString();
        }

        public async Task<GrpcResult> Get(string url)
        {
            try
            {
                using (HttpClient httpClient = new HttpClient())
                {
                    var data = await httpClient.GetByteArrayAsync(url);
                    // var data = await response.Content.ReadAsByteArrayAsync();
                    if (data.Length > 5)
                    {
                        return new GrpcResult()
                        {
                            code = 0,
                            status = true,
                            message = "请求成功",
                            results = data.Skip(5).ToArray()
                        };
                    }
                    else
                    {
                        return new GrpcResult()
                        {
                            code = -102,
                            status = false,
                            message = "请求失败,没有数据返回",
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                return new GrpcResult()
                {
                    code = ex.HResult,
                    status = false,
                    message = "发送Http请求失败" + ex.Message
                };
            }
        }
    }

    public class GrpcResult
    {
        public int code { get; set; }
        public string message { get; set; }
        public byte[] results { get; set; }
        public bool status { get; set; }

        #region 定位日志

        /// <summary>
        /// HTTP 状态码
        /// </summary>
        public int statusCode { get; set; }

        public string contentType { get; set; }

        public string grpcStatus { get; set; }

        public string grpcEncoding { get; set; }

        public string biliStatusCode { get; set; }

        /// <summary>
        /// 实际收到的响应体长度
        /// </summary>
        public int dataLength { get; set; }

        /// <summary>
        /// gRPC 帧头第 1 字节（0=未压缩，1=压缩）
        /// </summary>
        public int frameFlag { get; set; }

        /// <summary>
        /// gRPC 帧头第 2~5 字节声明的消息长度
        /// </summary>
        public long frameLength { get; set; }

        /// <summary>
        /// 响应体前若干字节（十六进制）
        /// </summary>
        public string headHex { get; set; }

        /// <summary>
        /// 响应体前若干字节（可见字符预览）
        /// </summary>
        public string headText { get; set; }

        public string Diag()
        {
            return $"http={statusCode}" +
                   $",grpc-status={(string.IsNullOrEmpty(grpcStatus) ? "-" : grpcStatus)}" +
                   $",grpc-encoding={(string.IsNullOrEmpty(grpcEncoding) ? "-" : grpcEncoding)}" +
                   $",content-type={(string.IsNullOrEmpty(contentType) ? "-" : contentType)}" +
                   $",bili-status={(string.IsNullOrEmpty(biliStatusCode) ? "-" : biliStatusCode)}" +
                   $",bodyLen={dataLength}" +
                   $",frameFlag={frameFlag}" +
                   $",frameLen={frameLength}" +
                   $",headHex=[{headHex}]" +
                   $",headText=[{headText}]";
        }

        #endregion
    }
}
