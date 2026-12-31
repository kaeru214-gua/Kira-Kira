#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Globalization;
using System.Text.RegularExpressions;

namespace kirakira.WPF.Services
{
    internal sealed class ClipMessage
    {
        internal readonly double Time;
        internal readonly string Text;
        internal readonly bool Sc;
        internal readonly double Price;
        internal string Key="";
        internal ClipMessage(double time,string text,bool sc=false,double price=0){
            Time=time;Text=text;Sc=sc;Price=price>0&&price<1e9?price:0;
        }
        internal string Display=>!Sc?Text:(Price>0?"SC ¥"+Price.ToString("0.##",CultureInfo.InvariantCulture):"SC")+"  "+Text;
        internal string Color=>!Sc?"FFFFFF":Price>=500?"FF878B":Price>=100?"FFCA65":"71E6FF";
        // Distinguish even identical comments posted together. Never persist the original chat text.
        internal void Identify(int ordinal){
            uint h=2166136261;
            foreach(char c in Text)h=unchecked((h^c)*16777619);
            Key=FormattableString.Invariant($"{(long)(Time*1000)}-{ordinal}-{h:X8}");
        }
        static readonly Regex Tags=new(@"\{[^}]*\}",RegexOptions.Compiled,TimeSpan.FromMilliseconds(150));
        static readonly Regex Amount=new(@"^(?:SC\s*)?[¥￥]\s*(\d{1,8}(?:\.\d{1,2})?)\s*",RegexOptions.IgnoreCase);
        static readonly Regex CardPrice=new(@"^SuperChat\s+(?:CNY|RMB|[¥￥])\s*(\d+(?:\.\d+)?)$",RegexOptions.IgnoreCase);
        internal static List<ClipMessage> FromAss(string path,CancellationToken ct){
            var result=new List<ClipMessage>();
            // DanmakuFactory writes each animated MSG card as adjacent drawing, user, price
            // and body rows. Successive animation phases share a boundary.
            string lastUser="",pendingUser="",lastText="";
            double pendingPrice=0,lastPrice=-1;
            TimeSpan pendingStart=TimeSpan.MinValue,lastEnd=TimeSpan.MinValue;
            foreach(var row in File.ReadLines(path)){
                ct.ThrowIfCancellationRequested();
                if(!row.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase))continue;
                var f=row.Split(new[]{','},10);
                if(f.Length!=10||!TimeSpan.TryParse(f[1],CultureInfo.InvariantCulture,out var stamp)||stamp.TotalSeconds<0||stamp.TotalDays>=1)continue;
                if(Regex.IsMatch(f[9],@"\\p[1-9]"))continue;
                var text=Tags.Replace(f[9],"").Replace(@"\N"," ").Replace(@"\n"," ").Replace(@"\h"," ").Trim();
                if(text.Length==0)continue;
                string style=f[3].Trim().ToUpperInvariant();
                bool sc=style=="SC"||style.Contains("SUPERCHAT")||text.StartsWith("SC ¥",StringComparison.Ordinal);
                var amount=Amount.Match(text);
                if(style=="MSG"){
                    if(pendingStart==stamp){
                        pendingStart=TimeSpan.MinValue;
                        if(stamp!=lastEnd||pendingUser!=lastUser||text!=lastText||pendingPrice!=lastPrice)
                            result.Add(new ClipMessage(stamp.TotalSeconds,text,true,pendingPrice));
                        lastUser=pendingUser;lastText=text;lastPrice=pendingPrice;
                        TimeSpan.TryParse(f[2],CultureInfo.InvariantCulture,out lastEnd);
                        continue;
                    }
                    var card=CardPrice.Match(text);
                    if(card.Success){
                        pendingStart=stamp;
                        double.TryParse(card.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out pendingPrice);
                        continue;
                    }
                    if(!amount.Success){pendingUser=text;continue;}
                    sc=true;
                }
                double price=0;
                if(sc&&amount.Success){
                    double.TryParse(amount.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out price);
                    text=text.Substring(amount.Length);
                }
                result.Add(new ClipMessage(stamp.TotalSeconds,text,sc,price));
            }
            return result.OrderBy(m=>m.Time).ToList();
        }
    }

    internal sealed class ChatOptions
    {
        public int Area=30,Density=100,Size=40,Speed=300,Opacity=100;
        public bool Unique,OnlySc,HideSc,Custom;
        public string Words="";
        public string[] Hidden=Array.Empty<string>();
        public void Validate(){
            if(Area<10||Area>100||Density<10||Density>100||Size<28||Size>56||
                (Speed!=200&&Speed!=300&&Speed!=400)||Opacity<30||Opacity>100||
                Words==null||Words.Length>200||Hidden==null||Hidden.Length>50000||
                Hidden.Any(k=>k==null||k.Length>64)||OnlySc&&HideSc)
                throw new InvalidDataException("弹幕设置不正确。");
        }
        internal string[] Blocks()=>Words.Split(new[]{',','，','、',';','；'},StringSplitOptions.RemoveEmptyEntries)
            .Select(s=>s.Trim()).Where(s=>s.Length>0).ToArray();
    }
}
