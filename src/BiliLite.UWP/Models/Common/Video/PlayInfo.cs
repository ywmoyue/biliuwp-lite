//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

using BiliLite.Models.Common.Player;
using BiliLite.Models.Common.Season;
using System.Collections.Generic;

namespace BiliLite.Models.Common.Video
{
    public class PlayInfo
    {
        /// <summary>
        /// 播放模式
        /// </summary>
        public VideoPlayType play_mode { get; set; }
        /// <summary>
        /// 排序
        /// </summary>
        public int order { get; set; }
        /// <summary>
        /// 专题ID
        /// </summary>
        public int season_id { get; set; }
        /// <summary>
        /// 专题类型
        /// </summary>
        public int season_type { get; set; }
        /// <summary>
        /// 专题分集ID
        /// </summary>
        public string ep_id { get; set; }
        /// <summary>
        /// 视频ID
        /// </summary>
        public string avid { get; set; }
        /// <summary>
        /// 视频bvid
        /// </summary>
        public string bvid { get; set; }
        /// <summary>
        /// 必须，视频分集ID
        /// </summary>
        public string cid { get; set; }
        /// <summary>
        /// 标题
        /// </summary>
        public string title { get; set; }
        /// <summary>
        /// 封面，用于系统媒体控制（音量浮层）显示，可为网络地址/协议相对地址/本地文件路径
        /// </summary>
        public string cover { get; set; }
        /// <summary>
        /// 是否VIP
        /// </summary>
        public bool is_vip { get; set; }
        /// <summary>
        /// 是否互动视频
        /// </summary>
        public bool is_interaction { get; set; } = false;
        /// <summary>
        /// 互动视频分支ID
        /// </summary>
        public int node_id { get; set; } = 0;
        /// <summary>
        /// 时长（秒）
        /// </summary>
        public long duration { get; set; }
        public LocalPlayInfo LocalPlayInfo { get; set; }
        public object parameter { get; set; }

        public string area { get; set; } = "";

        public string TitlePage { get; set; }

        public string TitlePart { get; set; }

        public bool ShowTitlePart => TitlePage != null;

        public EpisodeSkip EpisodeSkip { get; set; }
    }
}
