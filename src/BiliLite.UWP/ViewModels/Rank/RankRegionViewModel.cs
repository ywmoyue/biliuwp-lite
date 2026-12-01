using System.Collections.Generic;
using System.Collections.ObjectModel;
using BiliLite.Models.Common;
using BiliLite.Models.Common.Rank;
using BiliLite.ViewModels.Common;
using PropertyChanged;

namespace BiliLite.ViewModels.Rank
{
    public class RankRegionViewModel : BaseViewModel
    {
        public RankRegionViewModel(int id, string rname, RankRegionType type = RankRegionType.All)
        {
            this.Rid = id;
            this.Name = rname;
            this.Type = type;
        }

        [DoNotNotify]
        public string Name { get; set; }

        [DoNotNotify]
        public int Rid { get; set; }

        public string ToolTip { get; set; }

        [DoNotNotify]
        public RankRegionType Type { get; set; }

        /// <summary>
        /// 该分区的榜单。用 ObservableCollection 而不是 List：拉黑 UP 主后要从列表里移除卡片，
        /// List 的增删不会通知 UI（x:Bind OneWay），只有集合变更才会即时刷新。
        /// </summary>
        public ObservableCollection<RankItemModel> Items { get; set; }
    }
}