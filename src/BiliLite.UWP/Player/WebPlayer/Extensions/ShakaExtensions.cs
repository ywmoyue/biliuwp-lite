
using BiliLite.Models;
using BiliLite.Models.Common.Video.PlayUrlInfos;
using System;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using BiliLite.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BiliLite.Player.ShakaPlayer.Extensions
{
    public static class ShakaExtensions
    {
        private static readonly ILogger _logger = GlobalLogger.FromCurrentType();

        public static async Task<string> CreateMpdFiles(this GenerateMPDModel model)
        {
            var mpdString = GenerateMpd(model);

            var tempFileService = App.ServiceProvider.GetRequiredService<TempFileService>();

            var tempFile = await tempFileService.CreateTempFile();

            await FileIO.WriteTextAsync(tempFile, mpdString);

            var folder = await tempFile.GetParentAsync();

            return tempFile.Path.Replace(folder.Path, "https://temp.bililte.service").Replace("\\", "/");
        }

        public static string GenerateMpd(GenerateMPDModel model)
        {
            if (model == null)
            {
                throw new ArgumentNullException(nameof(model));
            }

            // 对 URL 进行 XML 转义（替换 & 为 &amp;）
            string escapedVideoUrl = EscapeXmlUrl(model.VideoUrl);
            string escapedAudioUrl = EscapeXmlUrl(model.AudioUrl);

            // MPD模板字符串
            var mpdTemplate = new StringBuilder(@"<?xml version=""1.0"" encoding=""UTF-8""?>
<MPD xmlns=""urn:mpeg:dash:schema:mpd:2011"" 
     xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance""
     xsi:schemaLocation=""urn:mpeg:dash:schema:mpd:2011 DASH-MPD.xsd""
     type=""dynamic""
     mediaPresentationDuration=""PT{0}S""
timeShiftBufferDepth=""PT1S"" minimumUpdatePeriod=""PT1H"" maxSegmentDuration=""PT3S"" minBufferTime=""PT1S"" 
profiles=""urn:mpeg:dash:profile:isoff-live:2011,urn:com:dashif:dash264"">
    <Period start=""PT0S"" duration=""PT{1}S"">
        {2}
    </Period>
</MPD>");

            var adaptationSets = new StringBuilder();
            bool hasVideo = !string.IsNullOrEmpty(escapedVideoUrl);
            bool hasAudio = !string.IsNullOrEmpty(escapedAudioUrl);

            // 视频AdaptationSet
            if (hasVideo)
            {
                var videoRepresentation = $@"
            <Representation id=""{model.VideoID}""
                           bandwidth=""{model.VideoBandwidth}""
                           codecs=""{model.VideoCodec}""
                           width=""{model.VideoWidth}""
                           height=""{model.VideoHeight}""
                           frameRate=""{model.VideoFrameRate}""
                           mimeType=""video/mp4"">
                <SegmentTemplate
                    timescale=""16000""
                    duration=""16000""
                    media=""{escapedVideoUrl}""
                    startNumber=""1""/>
            </Representation>";

                adaptationSets.Append($@"
        <AdaptationSet id=""1""
                      contentType=""video""
                      startWithSAP=""1""
                      segmentAlignment=""true""
                      subsegmentAlignment=""true""
                      subsegmentStartsWithSAP=""1"">
            {videoRepresentation}
        </AdaptationSet>");
            }

            // 音频AdaptationSet
            if (hasAudio)
            {
                var audioRepresentation = $@"
            <Representation id=""{model.AudioID}""
                           bandwidth=""{model.AudioBandwidth}""
                           codecs=""{model.AudioCodec}""
                           mimeType=""audio/mp4"">
                <SegmentTemplate
                    duration=""16000""
                    media=""{escapedAudioUrl}""
                    startNumber=""1""/>
            </Representation>";

                adaptationSets.Append($@"
        <AdaptationSet id=""2""
                      contentType=""audio""
                      startWithSAP=""1""
                      segmentAlignment=""true""
                      subsegmentAlignment=""true""
                      subsegmentStartsWithSAP=""1""
                      lang=""en"">
            {audioRepresentation}
        </AdaptationSet>");
            }

            // 计算持续时间（秒）
            double durationSeconds = model.DurationMS / 1000.0;

            // 替换模板中的占位符
            string mpdContent = string.Format(mpdTemplate.ToString(),
                durationSeconds,
                durationSeconds,
                adaptationSets.ToString());

            return mpdContent;
        }

        /// <summary>
        /// 解析视频容器类型：在线以 playurl 返回的 mimeType 为准，本地文件按常见容器兜底。
        /// </summary>
        public static string ResolveVideoContentType(bool isLocal, string apiMimeType)
        {
            if (!isLocal && !string.IsNullOrWhiteSpace(apiMimeType))
            {
                return apiMimeType;
            }

            return "video/mp4";
        }

        /// <summary>
        /// 解析音频容器类型。
        /// 注意：这里的 MIME 描述的是**容器**而不是编码——B 站的无损音质是 FLAC，但
        /// 依然封装在 m4s(fMP4) 里，容器类型仍是 audio/mp4；所以不能按 codec 去猜。
        /// 在线流以 playurl 返回的 mimeType 为准（缺失时回退 audio/mp4）；
        /// 本地文件（下载/预下载）按扩展名判断，独立的 flac/mp3 文件才映射到各自类型。
        /// </summary>
        public static string ResolveAudioContentType(string url, bool isLocal, string apiMimeType)
        {
            if (isLocal)
            {
                switch (GetLocalAudioExtension(url))
                {
                    case ".mp3":
                        return "audio/mpeg";
                    case ".flac":
                        return "audio/flac";
                    case ".m4s":
                    case ".m4a":
                    case ".mp4":
                        return "audio/mp4";
                }

                return "audio/mp4";
            }

            return string.IsNullOrWhiteSpace(apiMimeType) ? "audio/mp4" : apiMimeType;
        }

        private static string GetLocalAudioExtension(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            var queryIndex = url.IndexOf('?');
            var path = queryIndex >= 0 ? url.Substring(0, queryIndex) : url;
            var extensionIndex = path.LastIndexOf('.');
            if (extensionIndex < 0 || extensionIndex == path.Length - 1)
            {
                return null;
            }

            var extension = path.Substring(extensionIndex);
            return extension.Length > 6 ? null : extension.ToLowerInvariant();
        }

        /// <summary>
        /// 是否具备生成 WebPlayer DASH(MPD) 所需的分片索引信息。
        /// 缺少 segment_base（indexRange/Initialization）时无法做单文件 DASH，需要回退音视频分离模式。
        /// </summary>
        public static bool CanBuildDashManifest(BiliDashPlayUrlInfo dashInfo)
        {
            if (dashInfo?.Video == null || string.IsNullOrWhiteSpace(dashInfo.Video.Url))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(dashInfo.Video.SegmentBaseIndexRange)
                || string.IsNullOrWhiteSpace(dashInfo.Video.SegmentBaseInitialization))
            {
                return false;
            }

            // 有音轨时必须也能取到音轨的索引信息，否则整条音轨会缺失
            if (dashInfo.Audio != null && !string.IsNullOrWhiteSpace(dashInfo.Audio.Url))
            {
                return !string.IsNullOrWhiteSpace(dashInfo.Audio.SegmentBaseIndexRange)
                       && !string.IsNullOrWhiteSpace(dashInfo.Audio.SegmentBaseInitialization);
            }

            return true;
        }

        /// <summary>
        /// 生成供 WebPlayer(shaka) 播放的静态 DASH MPD。
        /// 结构与 Native 播放器使用的 MPD 一致（isoff-on-demand + SegmentBase），
        /// 区别是 BaseURL 必须是绝对地址，页面侧才能直接按 URL 拉流。
        /// </summary>
        /// <param name="videoUrl">已完成本地路径映射的视频地址</param>
        /// <param name="audioUrl">已完成本地路径映射的音频地址，为空时只生成视频轨</param>
        /// <param name="durationSeconds">权威时长（秒）；playurl 未返回时长时由调用方用播放信息兜底</param>
        public static string BuildDashManifest(BiliDashPlayUrlInfo dashInfo, string videoUrl, string audioUrl,
            double durationSeconds = 0)
        {
            if (!CanBuildDashManifest(dashInfo))
            {
                return null;
            }

            var duration = durationSeconds > 0 ? durationSeconds : dashInfo.Duration;

            var hasAudio = dashInfo.Audio != null
                           && !string.IsNullOrWhiteSpace(audioUrl)
                           && !string.IsNullOrWhiteSpace(dashInfo.Audio.SegmentBaseIndexRange)
                           && !string.IsNullOrWhiteSpace(dashInfo.Audio.SegmentBaseInitialization);

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.Append("<MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\"");
            sb.Append(" profiles=\"urn:mpeg:dash:profile:isoff-on-demand:2011\"");
            sb.Append(" type=\"static\"");
            if (duration > 0)
            {
                sb.Append($" mediaPresentationDuration=\"PT{duration}S\"");
            }

            sb.Append(" minBufferTime=\"PT1.5S\">");
            // 显式给出 Period 时长：缺少 mediaPresentationDuration 时 shaka 只能依赖 sidx 推算时间轴，
            // 一旦推算偏差就会出现"起播位置不对/进度跳到末尾"这类问题。
            sb.Append(duration > 0 ? $"<Period start=\"PT0S\" duration=\"PT{duration}S\">" : "<Period start=\"PT0S\">");

            AppendAdaptationSet(sb, "video", dashInfo.Video, videoUrl, true);
            if (hasAudio)
            {
                AppendAdaptationSet(sb, "audio", dashInfo.Audio, audioUrl, false);
            }

            sb.Append("</Period></MPD>");
            return sb.ToString();
        }

        private static void AppendAdaptationSet(StringBuilder sb, string contentType, BiliDashItem item,
            string baseUrl, bool isVideo)
        {
            var mimeType = string.IsNullOrWhiteSpace(item.MimeType)
                ? (isVideo ? "video/mp4" : "audio/mp4")
                : item.MimeType;

            sb.Append($"<AdaptationSet contentType=\"{contentType}\" mimeType=\"{mimeType}\""
                      + " segmentAlignment=\"true\" startWithSAP=\"1\">");
            sb.Append($"<Representation id=\"{item.ID}\""
                      + $" bandwidth=\"{item.BandWidth}\""
                      + $" codecs=\"{item.Codecs}\"");
            if (isVideo && item.Width > 0 && item.Height > 0)
            {
                sb.Append($" width=\"{item.Width}\" height=\"{item.Height}\"");
            }

            sb.Append($" mimeType=\"{mimeType}\">");
            sb.Append($"<BaseURL>{EscapeXmlUrl(baseUrl)}</BaseURL>");
            sb.Append($"<SegmentBase indexRange=\"{item.SegmentBaseIndexRange}\">");
            sb.Append($"<Initialization range=\"{item.SegmentBaseInitialization}\"/>");
            sb.Append("</SegmentBase>");
            sb.Append("</Representation>");
            sb.Append("</AdaptationSet>");
        }

        /// <summary>
        /// 转义 XML 中的特殊字符（如 & 转为 &amp;）
        /// </summary>
        private static string EscapeXmlUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
                return url;

            // 先替换 & 为 &amp;
            url = url.Replace("&", "&amp;");

            // 确保 &amp;amp; 不会重复转义
            url = url.Replace("&amp;amp;", "&amp;");

            return url;
        }
    }
}
