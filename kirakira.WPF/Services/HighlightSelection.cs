using System;
using System.Collections.Generic;
using System.Linq;

namespace kirakira.WPF.Services
{
    internal static class HighlightSelection
    {
        static readonly string[] breaks = {"马上回来","离开一下","暂时离开","稍后回来","休息一下","中场休息","等待开播","马上开播","直播准备中","请稍候","brb","be right back"};
        // Positive lag means that the same event occurs later in the second file.
        internal static int Lag(int[] a,int[] b,int radius){
            int length=Math.Min(a.Length,b.Length);
            if(length<100||radius<0)return int.MinValue;
            radius=Math.Min(radius,length/3);
            var scores=new double[2*radius+1];
            for(int lag=-radius;lag<=radius;lag++){
                int begin=Math.Max(1,1-lag),end=Math.Min(length,length-lag),n=end-begin;
                double xy=0,xx=0,yy=0,x=0,y=0;
                for(int i=begin;i<end;i++){
                    double u=Math.Log(1d+Math.Abs(a[i]))-Math.Log(1d+Math.Abs(a[i-1]));
                    double v=Math.Log(1d+Math.Abs(b[i+lag]))-Math.Log(1d+Math.Abs(b[i+lag-1]));
                    x+=u;y+=v;xx+=u*u;yy+=v*v;xy+=u*v;
                }
                double denom=Math.Sqrt(Math.Max(0,(xx-x*x/n)*(yy-y*y/n)));
                scores[lag+radius]=denom<.001?0:(xy-x*y/n)/denom;
            }
            int best=Array.IndexOf(scores,scores.Max());
            if(scores[best]<.28||scores.Where((s,i)=>Math.Abs(i-best)>2).Any(s=>s>scores[best]-.07))return int.MinValue;
            return best-radius;
        }
        internal static bool Intermission(string reason)
            => !string.IsNullOrEmpty(reason) && !reason.StartsWith("手动标记",StringComparison.Ordinal)
                && breaks.Any(s=>reason.IndexOf(s,StringComparison.OrdinalIgnoreCase)>=0);

        // Return time pairs. Adjacent words from the same selected speaker
        // share one interval so their margins don't produce repeated cuts.
        internal static double[] MergeSpeech(double[] pairs,double duration,double margin)
        {
            if(pairs.Length%2!=0||!(duration>0)||!(margin>=0&&margin<=3))return Array.Empty<double>();
            var output=new List<double>();
            foreach(var i in Enumerable.Range(0,pairs.Length/2).Select(k=>k*2).OrderBy(k=>pairs[k]))
            {
                if(!(pairs[i+1]>pairs[i] && pairs[i]<duration && pairs[i+1]>0))continue;
                double a=Math.Max(0,pairs[i]-margin), b=Math.Min(duration,pairs[i+1]+margin);
                if(output.Count>0 && a<=output[output.Count-1]+.08)
                    output[output.Count-1]=Math.Max(output[output.Count-1],b);
                else if(b-a>=.5){output.Add(a);output.Add(b);}
            }
            return output.ToArray();
        }
    }
}
