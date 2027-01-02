#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        CancellationTokenSource? waveJob;
        int[]? peaks;
        double waveOrigin;
        void StopWave(){
            waveJob?.Cancel();waveJob?.Dispose();waveJob=null;
            peaks=null;Wave.Data=WaveSpeech.Data=WaveQuiet.Data=null;
        }
        async void RequestWave()
        {
            if(waveJob!=null||editSession==null||ProMode.IsChecked!=true||stripSpan<=0||source.Duration<=0)return;
            waveJob=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            var token=waveJob.Token;
            var path=source.Path;var start=waveOrigin=Math.Max(0,stripOffset-originalDelayMs/1000d);var span=stripSpan;
            try{
                await Task.Delay(420,token);
                var result=await Task.Run(()=>ClipWave.Peaks(path,start,span,2048,token),token);
                if(token.IsCancellationRequested)return;
                peaks=result;PaintWave();
            }
            catch(OperationCanceledException){}
            catch(Exception ex){if(!token.IsCancellationRequested)logger.Debug(ex,"音频波形不可用");}
        }
        void PositionWave(){
            double x=Track.ActualWidth*(waveOrigin+originalDelayMs/1000d-Pan.Value)/SpanSeconds;
            Canvas.SetLeft(Wave,x);Canvas.SetLeft(WaveSpeech,x);Canvas.SetLeft(WaveQuiet,x);
        }
        void PaintWave()
        {
            if(peaks==null||Track.ActualWidth<2)return;
            var geometry=new StreamGeometry();
            var width=Track.ActualWidth*stripSpan/SpanSeconds;
            int bars=Math.Max(1,Math.Min(4096,(int)(width/2)));
            var talk=new StreamGeometry();var quiet=new StreamGeometry();
            var marks=new bool[bars];double origin=waveOrigin+originalDelayMs/1000d;
            void Mark(double a,double b){
                if(b<=origin||a>=origin+stripSpan||stripSpan<=0)return;
                int from=Math.Max(0,(int)((a-origin)*bars/stripSpan));
                int to=Math.Min(bars,(int)Math.Ceiling((b-origin)*bars/stripSpan));
                for(int j=from;j<to;j++)marks[j]=true;
            }
            foreach(var l in LayerList.Items.OfType<ClipLayer>())if(l.Included&&l.Book!=null)
                foreach(var c in l.Book.Lines)Mark(l.Start+c.Start,l.End>0?Math.Min(l.End,l.Start+c.End):l.Start+c.End);
            foreach(var k in speech.Keys)Mark(k,k+3);
            using(var voices=talk.Open())
            using(var silent=quiet.Open())
            using(var drawing=geometry.Open()){
                for(int i=0;i<bars;i++){
                    int peak=0;
                    for(int j=i*peaks.Length/bars;j<Math.Max(i*peaks.Length/bars+1,(i+1)*peaks.Length/bars);j++)
                        peak=Math.Max(peak,peaks[j]);
                    var center=(TrackHost.Height+31)/2;
                    double x=(i+.5)*width/bars, height=Math.Max(.55,(center-59)*Math.Sqrt(peak/32768d));
                    var pen=peak<300?silent:marks[i]?voices:drawing;
                    pen.BeginFigure(new Point(x,center-height),false,false);
                    pen.LineTo(new Point(x,center+height),true,false);
                }
            }
            geometry.Freeze();Wave.Data=geometry;
            talk.Freeze();quiet.Freeze();WaveQuiet.Data=quiet;WaveSpeech.Data=talk;PositionWave();
        }

    }
}
