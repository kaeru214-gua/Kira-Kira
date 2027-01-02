using System;
using System.IO;

namespace kirakira.WPF.Services
{
    internal static class TimelineInput
    {
        internal static string Privacy(string text){
            if(string.IsNullOrWhiteSpace(text))return "";
            var clean=System.Text.RegularExpressions.Regex.Replace(text,@"[\s‐-]","");
            if(System.Text.RegularExpressions.Regex.IsMatch(clean,@"(?<!\d)\d{17}[\dXx](?!\d)"))return "疑似证件号";
            if(System.Text.RegularExpressions.Regex.IsMatch(clean,@"(?<!\d)(?:86)?1[3-9]\d{9}(?!\d)"))return "疑似手机号";
            if(System.Text.RegularExpressions.Regex.IsMatch(clean,@"(?<!\d)\d{16,19}(?!\d)"))return "疑似银行卡号或长编号";
            if(System.Text.RegularExpressions.Regex.IsMatch(text,@"(?i)(?:验证码|提取码|登录码|取件码|口令)\s*[为是：: ]*\s*[a-z0-9]{4,10}(?![a-z0-9])"))return "疑似验证码或口令";
            if(System.Text.RegularExpressions.Regex.IsMatch(text,@"(?i)(?:微信号?|QQ号?|联系我)\s*[：: ]+\s*[a-z0-9_-]{5,24}"))return "疑似联系方式";
            if(System.Text.RegularExpressions.Regex.IsMatch(text,@"[\w.+-]{1,64}@[\w.-]{1,128}\.[a-zA-Z]{2,}"))return "疑似邮箱";
            return "";
        }
        internal static bool CanSplit(double a,double b,double cut,double rate){
            double minimum=Math.Max(.5,.5*rate);
            return rate>=.5&&rate<=2&&a>=0&&cut-a>=minimum&&b-cut>=minimum;
        }
        internal static string Kind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".kkclip" => "project",
            ".kkmix" => "mix",
            ".mp4" or ".flv" or ".mkv" or ".mov" or ".webm" or ".ts" or ".m4v" or ".avi" => "video",
            _ => "asset"
        };
    }
}
