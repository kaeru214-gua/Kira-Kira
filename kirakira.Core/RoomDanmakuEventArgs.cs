using System;
using Newtonsoft.Json.Linq;

#nullable enable
namespace kirakira.Core
{
    /// <summary>实时播放页使用的公开弹幕事件参数，不暴露 Core 内部模型。</summary>
    public sealed class RoomDanmakuEventArgs : EventArgs
    {
        public RoomDanmakuEventArgs(string text, string userName, long userId,
            bool isSuperChat = false, double price = 0, int keepTime = 0, string? imageUrl = null)
        {
            ImageUrl = imageUrl;
            this.Text = text;
            this.UserName = userName;
            this.UserId = userId;
            this.IsSuperChat = isSuperChat;
            this.Price = price;
            this.KeepTime = keepTime;
        }

        public string MedalName { get; private set; } = "";
        public int MedalLevel { get; private set; }
        public int UserLevel { get; private set; }

        internal RoomDanmakuEventArgs WithBadges(JObject? raw)
        {
            if (raw == null) return this;
            static int Level(JToken? value) =>
                int.TryParse(value?.ToString(), out int n) && n > 0 && n <= 999 ? n : 0;
            var medal = raw.SelectToken("info[0][15].user.medal") as JObject
                ?? raw.SelectToken("data.uinfo.medal") as JObject
                ?? raw.SelectToken("data.medal_info") as JObject;
            var name = (medal?["name"] ?? medal?["medal_name"] ?? raw.SelectToken("info[3][1]"))?.ToString().Trim();
            if (name != null && name.Length > 0 && name.Length <= 24 && name.IndexOfAny(new[] {'\r','\n'}) < 0)
            {
                MedalName = name;
                MedalLevel = Level(medal?["level"] ?? medal?["medal_level"] ?? raw.SelectToken("info[3][0]"));
            }
            UserLevel = Level(raw.SelectToken("info[4][0]") ?? raw.SelectToken("data.user_info.user_level"));
            return this;
        }

        public string? ImageUrl { get; }
        public string Text { get; }
        public string UserName { get; }
        public long UserId { get; }
        public bool IsSuperChat { get; }
        public double Price { get; }
        public int KeepTime { get; }
    }
}
