using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
namespace kirakira.WPF.Controls
{
    // The lettering and ornament are separate layers so no accessory replaces a letter.
    internal sealed partial class AnniversaryArt
    {
        private static readonly Dictionary<(int,int,bool,bool),DrawingImage> Cache=new();
        // 60 is the wordmark and 61 is the chat tool.
        internal static bool IsTransport(int id) => id is >=54 and <=59 or 62 or 63;
        internal static bool IsNavigation(int id) => id is >=0 and <=7 or 12 or 13 or 14 or 61;
        internal const double BodySize = 28;
        // Additional drawing space for accessories does not participate in sizing the body.
        internal const double CanvasSize = 72;
        internal static DrawingImage Get(int theme,int icon,bool dark,bool active)
        {
            var key=(theme,icon,dark,active);
            if(Cache.TryGetValue(key,out var image))return image;
            var group=new DrawingGroup();
            using(var dc=group.Open()){
                var art=new AnniversaryArt(dc,theme,dark);
                bool logo=icon==60;
                var box=icon==3 ? new Rect(0,0,ProfileSize,ProfileSize) :
                    IsUtility(icon) ? new Rect(0,0,BodySize,BodySize) : IsTransport(icon)||IsNavigation(icon)
                    ? new Rect(-12,-12,CanvasSize,CanvasSize)
                    : new Rect(0,0,logo?216:48,logo?88:48);
                dc.DrawRectangle(Brushes.Transparent,null,box);
                group.ClipGeometry=new RectangleGeometry(box);
                if(logo)art.Word();
                else if(icon==3)art.Profile(dark);
                else if(IsUtility(icon))art.Utility(icon,dark);
                else if(IsTransport(icon))art.PlayerLayers(icon,active);
                else if(icon>=100)art.Fabric(icon-100,active);
                else art.Ornament(icon,active);
            }
            image=new DrawingImage(group);
            image.Freeze();
            return Cache[key]=image;
        }
        readonly DrawingContext dc;
        readonly int style;
        readonly Brush ink,accent,ribbon,gold=Paint("#EBB553"),paper=Paint("#FFF9E9"),coal=Paint("#32293F");
        static Brush Paint(string color)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        AnniversaryArt(DrawingContext dc,int style,bool dark)
        {
            this.dc=dc; this.style=style;
            accent=Paint(style==1?"#DA596C":style==2?"#E5789B":"#596BA1");
            ribbon=Paint(dark && style==3?"#55C3CA":style==1?"#39BEB4":style==2?"#51B6AE":"#35A7B5");
            ink=Paint(style==1?"#502E4D":style==2?"#85445A":"#302E51");
            if(style==0){ink=Paint("#A0161923");paper=Brushes.White;coal=Paint("#292C38");}
        }
        static Pen Edge(Brush color,double w)=>new Pen(color,w){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        void Path(string data,Brush fill,Brush edge=null,double width=1.6)=>
            dc.DrawGeometry(fill,edge==null?null:Edge(edge,width),Geometry.Parse(data));
        void Stroke(string data,Brush color,double width)=>Path(data,null,color,width);
        void Dot(double x,double y,double radius,Brush fill,Brush edge=null,double width=1.4)=>
            dc.DrawEllipse(fill,edge==null?null:Edge(edge,width),new Point(x,y),radius,radius);
        void At(double x,double y,double scale,double angle=0)
        {
            dc.PushTransform(new TranslateTransform(x,y));
            dc.PushTransform(new RotateTransform(angle));
            dc.PushTransform(new ScaleTransform(scale,scale));
        }
        void Back(){dc.Pop();dc.Pop();dc.Pop();}
        // These three icons have their own fills. Keep the 34-unit drawing coordinates
        // and the optical sizes used in the sidebar preview inside the shared body.
        internal static bool IsUtility(int icon) => icon is 6 or 13 or 14;

        void Utility(int icon, bool dark)
        {
            var size = icon switch { 14 => 26d, 13 => 29d, _ => 27d };
            dc.PushTransform(new TranslateTransform((BodySize - size) / 2, (BodySize - size) / 2));
            dc.PushTransform(new ScaleTransform(size / 34, size / 34));

            Brush Shade(string hex)
            {
                if (style == 0) return Paint(dark ? "#E1E4EF" : "#525563");
                var brush = (SolidColorBrush)Paint(hex);
                if (!dark) return brush;
                byte Lighten(byte channel) => (byte)(channel + (255 - channel) * .376);
                var c = brush.Color;
                return new SolidColorBrush(Color.FromRgb(Lighten(c.R), Lighten(c.G), Lighten(c.B)));
            }

            var body = Shade(style == 1 ? "#624482" : style == 2 ? "#E46687" : "#394676");
            var coat = Shade(style == 1 ? "#D94872" : style == 2 ? "#B93F62" : "#BA4266");
            var teal = Shade(style == 1 ? "#39BEB4" : style == 2 ? "#51B6AE" : "#35A7B5");
            var sea = Shade(style == 1 ? "#159F9B" : style == 2 ? "#2A9384" : "#438FAE");
            var trim = Shade("#EBB553");
            var center = new Point(17, 17);
            if (icon == 14)
            {
                var moon = Geometry.Parse("M18.2 4.9 C15.7 12.5 21.6 19.8 29.05 18.3 C30.3 18.06 31.05 18.83 30.73 20.15 C29.32 26.44 23.61 31 17 31 A14 14 0 0 1 16.4 3.01 C17.8 2.94 18.65 3.57 18.2 4.9 Z");
                dc.DrawGeometry(body, null, moon);
                if (style != 0)
                {
                    dc.PushClip(moon);
                    Path("M0 0H23L21 12Q10 15 3 22L0 22Z", coat);
                    Stroke("M2 22Q10 15 21 12", trim, 1.45);
                    Path("M6 33Q25 29 25 15H34V33Z", teal);
                    Stroke("M6 33Q25 29 25 15", trim, 1.4);
                    dc.Pop();
                }
            }
            else if (icon == 13)
            {
                var ray = Geometry.Parse("M16.22 3Q15.15 3 15.34 4.06L15.86 7.01Q16 7.8 16.69 7.8H17.31Q18 7.8 18.14 7.01L18.66 4.06Q18.85 3 17.78 3Z");
                for (int n = 0; n < 8; n++)
                {
                    var fill = n switch { 0 => coat, 4 => teal, 2 or 6 => body, _ => trim };
                    dc.PushTransform(new RotateTransform(n * 45, 17, 17));
                    dc.DrawGeometry(fill, null, ray);
                    dc.Pop();
                }
                Dot(17, 17, 7.45, body);
                if (style != 0)
                {
                    dc.PushClip(new EllipseGeometry(center, 7.45, 7.45));
                    Path("M7 8H28V16Q17 11.8 7 18Z", coat);
                    Path("M7 16Q17 22 28 16V26H7Z", sea);
                    dc.Pop();
                    Dot(17, 17, 5.42, trim);
                    Dot(17, 17, 3.42, Paint("#FFF9EA"));
                }
            }
            else
            {
                var gear = SettingsGear();
                dc.DrawGeometry(body, null, gear);
                if (style != 0)
                {
                    dc.PushClip(gear);
                    Path("M0 0H34V7L0 22Z", coat);
                    Stroke("M0 22L34 7", trim, 1.28);
                    Path("M0 32L34 17V34H0Z", sea);
                    Stroke("M0 32L34 17", trim, 1.28);
                    Dot(17, 17, 8.45, Shade(style == 1 ? "#583465" : style == 2 ? "#AD455F" : "#354675"));
                    Dot(17, 17, 6.67, trim);
                    dc.Pop();
                }
            }
            dc.Pop();
            dc.Pop();
        }

        static Geometry SettingsGear()
        {
            Point Polar(double degrees, double r)
            {
                double a = degrees * Math.PI / 180;
                return new Point(17 + r * Math.Cos(a), 17 + r * Math.Sin(a));
            }
            var gear = new StreamGeometry();
            using (var g = gear.Open())
            {
                g.BeginFigure(Polar(-22.5, 10.75), true, true);
                for (int n = 0; n < 8; n++)
                {
                    double a = n * 45;
                    void Line(double delta, double r) => g.LineTo(Polar(a + delta, r), true, true);
                    void Curve(double q, double r, double t, double z) =>
                        g.QuadraticBezierTo(Polar(a + q, r), Polar(a + t, z), true, true);
                    Line(-18, 10.75);
                    Curve(-14, 10.75, -12.4, 12.45);
                    Line(-10.5, 13.08);
                    Curve(-9.3, 14, -5, 14);
                    Line(5, 14);
                    Curve(9.3, 14, 10.5, 13.08);
                    Line(12.4, 12.45);
                    Curve(14, 10.75, 18, 10.75);
                    Line(22.5, 10.75);
                }
            }
            var hole = new EllipseGeometry(new Point(17, 17), 4.58, 4.58);
            return Geometry.Combine(gear, hole, GeometryCombineMode.Exclude, null, .005, ToleranceType.Absolute);
        }

        void Spark(double x,double y,double size,Brush color)
        {
            At(x,y,size);
            Path("M0 -6 Q1 -1 5 0 Q1 1 0 6 Q-1 1 -5 0 Q-1 -1 0 -6Z",color);
            Back();
        }
        void Bow(double x,double y,double scale,Brush a,Brush b)
        {
            At(x,y,scale);
            Path("M0 0 Q-14 -12 -11 0 Q-12 11 0 0Z",a,ink,1.6);
            Path("M0 0 Q14 -12 11 0 Q12 11 0 0Z",b,ink,1.6);
            Dot(0,0,3.2,gold,ink);Back();
        }
        void Watch(double x,double y,double scale)
        {
            At(x,y,scale);Dot(0,0,8,gold,ink,2);Dot(0,0,6,paper);
            Stroke("M0 -4V0L3 2",coal,1.8);Back();
        }
        void SearchBow()
        {
            // The bow spans the tangent of the lens, perpendicular to the handle.
            dc.PushTransform(new RotateTransform(-45));
            for(int side=-1;side<=1;side+=2){
                dc.PushTransform(new ScaleTransform(side,1));
                Path("M1 0 Q11 -10 10 0 Q11 10 1 0Z",Paint("#FFA1BD"),ink,1.75);
                Stroke("M3 0L6.5 -1",paper,1.4);
                dc.Pop();
            }
            Dot(0,0,2.85,gold,ink,1.4);
            dc.Pop();
        }
        void SearchPlumes()
        {
            // The two quills share the lens joint, leaving the handle uncovered.
            Path("M0 0 C-7 -3 -6 -12 -2 -17 L0 -11 L1 -13 Q5 -6 0 0Z",paper,ink,1.55);
            Stroke("M0 0 Q-2 -5 -2 -10",ribbon,1.55);
            Path("M0 0 Q4 -13 15 -10 L10 -6 L13 -6 Q9 0 0 0Z",Paint("#BFEFF3"),ink,1.55);
            Stroke("M0 0 Q5 -5 10 -7",accent,1.4);
            Path("M0 -3.8L3.5 0 0 3.8 -3.5 0Z",gold,ink,1.25);
        }
        void Feather()
        {
            Path("M0 0Q-4 -20 -24 -14L-16 -12L-20 -10Q-11 -11 0 0Z",paper,ink);
            Stroke("M-17 -13Q-5 -9 0 0",ribbon,1.5);
        }
        void Hat()
        {
            if(style==1){
                Path("M-12 0L-14 -14H14L12 0Z",accent,ink,2);
                Path("M-10 -9L-5 -14L0 -9L-5 -4ZM0 -9L5 -14L10 -9L5 -4Z",paper);
                Path("M-13 -5H13V0H-13Z",ribbon);
                Stroke("M-19 0Q0 3 19 0",coal,5);
                Path("M-10 -3Q-23 -17 -17 -21Q-12 -23 -9 -15L-5 -3ZM7 -3Q8 -24 18 -23Q23 -19 11 -2Z",paper,ink,1.7);
                Stroke("M-15 -16L-9 -6M15 -17L10 -6",ribbon,2.9);
                Dot(-9,-3,3.8,paper);Dot(9,-3,3.8,paper);
            }else if(style==2){
                At(4,-14,.83,96);Feather();Back();
                Path("M-14 -16Q0 -20 14 -16V0Q0 4 -14 0Z",ribbon,ink,2);
                Path("M-6 -16H6V1H-6Z",accent);
                Stroke("M-14 -15H14M-14 0H14M-6 -15V0M6 -15V0",gold,2.5);
                Spark(0,-7,.72,paper);
                Dot(-13,-8,2,gold);Dot(13,-8,2,gold);
            }else{
                Path("M-13 0L-16 -14L0 -20L16 -14L13 0Z",Paint("#C04C6D"),coal,2);
                Path("M-14 -7H14V-1H-14Z",paper);
                Path("M-8 -4L-5 -7L-2 -4L-5 -1ZM2 -4L5 -7L8 -4L5 -1Z",ribbon);
                Stroke("M-19 0H19",coal,5);Stroke("M-18 -2H18",gold,1.8);
                Spark(0,-21,1,gold);
                At(-11,-1,.88,21);Feather();Back();
                At(-11,-1,.7,-20);Feather();Back();
                Dot(-12,-2,3,gold);
            }
        }
        // Two impressions of the same hand-lettered master. The counter in the
        // lowercase a and the gaps between strokes are part of the master itself.
        const string Kira=
            "F0 M1 2 L12 0 L11 21 L21 12 L28 18 L15 28 L27 39 L18 44 L10 34 L10 42 L0 43 Z "+
            "M30 14 L40 12 L39 41 L28 43 Z "+
            "M43 15 L52 13 L53 17 Q57 11 65 12 L63 23 Q53 22 53 31 L53 42 L42 43 Z "+
            "M92 12 L91 42 L82 43 L81 40 C69 48 60 38 63 26 Q66 10 82 15 L83 13 Z "+
            "M81 23 Q73 21 73 30 Q73 36 80 32 Z";
        void Letters(bool second)
        {
            At(second?115:15,23,1);
            dc.PushTransform(new SkewTransform(-7,0));
            var body=Geometry.Parse(Kira);
            if(style==0)
            {
                var fill=Paint(second?"#FC966E":"#DB7D74");
                dc.DrawGeometry(fill,Edge(fill,2.5),body);
                dc.Pop();Back();
                return;
            }
            dc.DrawGeometry(ink,Edge(paper,5.4),body);
            dc.DrawGeometry(ink,Edge(ink,2.8),body);
            dc.PushClip(body);
            Brush main=style==1?Paint("#8056A2"):style==2?Paint("#DD6C90"):Paint("#5669A4");
            dc.DrawRectangle(main,null,new Rect(-2,-2,100,50));
            if(style==1){
                    Path("M0 0H98V13L0 24Z",Paint("#AF85CE"));
                    Path("M-2 35L95 31V46H-2Z",Coat);
                    Stroke("M0 34L95 30",gold,2);
                    Stroke("M0 39L95 35",ribbon,2.2);
            }else if(style==2){
                Path("M0 0H98V14L0 27Z",Paint("#F8AC75"));
                Path("M-2 38L95 32V46H-2Z",Paint("#367C79"));
                Stroke("M0 35L93 29M0 39L93 33",gold,1.45);
                Stroke("M4 4V32M33 17V31M47 20V29M87 15V25",paper,1.65);
                Dot(6,27,2,gold);Dot(34,24,2,gold);Dot(48,21,2,gold);
            }else{
                    Path("M0 0H98V14L0 24Z",Paint("#899ED1"));
                    Path("M-2 37L95 31V46H-2Z",Coat);
                    Stroke("M0 35L94 29",gold,2);
                    Stroke("M0 39L94 33",ribbon,2.6);
            }
            Stroke("M3 5L3 12M31 16L36 15M45 17L49 16M69 21L73 18",paper,1.75);
            dc.Pop();
            dc.Pop();Back();
        }
        void Word()
        {
            if(style==0)
            {
                Letters(false); Letters(true);
                var star=Geometry.Parse("M0 -10 L3 -3 L10 -2 L5 3 L6 10 L0 6 L-7 10 L-5 3 L-10 -2 L-3 -3Z");
                At(49,23,.86,10);dc.DrawGeometry(null,Edge(Paint("#F47EAA"),3.5),star);Back();
                At(149,23,.97,10);dc.DrawGeometry(Paint("#FFBC35"),null,star);Back();
                return;
            }
            if(style==1){
                // Layered scalloped hem, pocket chain and two hanging pom-poms.
                Path("M9 62 Q46 77 99 64L114 70Q90 76 84 74Q71 85 60 77Q51 86 39 77Q22 81 9 62Z",paper,ink,2);
                Stroke("M13 66Q43 83 102 67",ribbon,4);
                Path("M100 66Q166 82 206 62L195 75L188 74Q148 87 100 71Z",Coat,ink);
                Stroke("M122 70Q136 93 166 74M130 72Q160 88 193 72",gold,2.2);
                Dot(165,75,3,paper,ink);Dot(192,73,3,paper,ink);
            }else if(style==2){
                Path("M9 62Q42 77 94 67T207 62Q182 78 142 75L103 80L59 75L35 77Z",paper,ink);
                Stroke("M12 67Q56 80 107 70T206 65M18 74Q61 86 107 77T199 72",gold,2.4);
                for(int i=0;i<3;i++){
                    At(58+48*i,77-i*2,.77,-9);
                    Stroke("M0 0V-12L7 -10",ink,3);Dot(-3,0,4,Coat,ink);Back();
                }
            }else{
                Path("M6 67L42 61Q105 81 189 61L211 69L195 72L201 82L179 76Q80 92 6 67Z",ribbon,ink,2);
                Stroke("M19 69Q79 90 191 70",gold,2);
                Path("M92 67L106 72L126 65L115 81L106 75L98 83Z",coal,gold);
            }
            Letters(false);Letters(true);
            At(style==3?26:22,26,style==3?.88:.98,-12);Hat();Back();
            if(style==1){
                Watch(49,27,.98);
                Bow(149,27,1.05,Coat,ribbon);
                Path("M112 20L119 7L129 17L121 30Z",ribbon,ink);
                Path("M127 19L135 9L144 18L135 29Z",accent,ink);
                Spark(135,19,.62,paper);
                Stroke("M55 23Q82 0 110 21",gold,2.3);Dot(82,12,3,gold);
                Rosette(106,73,.78);
            }else if(style==2){
                Bow(49,27,1,ribbon,paper);Bow(149,27,1,accent,paper);
                Stroke("M118 30C141 16 119 0 118 14C117 26 139 23 130 32Q126 36 122 32",ink,5.4);
                Stroke("M118 30C141 16 119 0 118 14C117 26 139 23 130 32Q126 36 122 32",gold,2.9);
                Stroke("M74 25V11L91 7V21",ink,3.6);
                Dot(70,25,4.9,accent,ink);Dot(87,21,4.9,ribbon,ink);
                At(201,27,.95,0);Feather();Back();
                Rosette(107,71,.84);
            }else{
                Spark(49,26,1.68,gold);
                Path("M108 15L120 22L134 14L128 30L120 27L112 32Z",coal,gold,2);
                Rosette(120,22,.78);
                Dot(149,27,8,gold,ink,2);Spark(149,27,1,ink);
                At(193,30,1.15,2);Feather();Back();
                At(191,31,.86,-30);Feather();Back();
                Spark(106,73,1.27,gold);
            }
            Spark(207,29,1.16,gold);Spark(163,15,.82,ribbon);
        }
        Brush Hair=>Paint(style==1?"#4D3869":style==2?"#CF775C":"#6273A1");
        Brush Coat=>Paint(style==1?"#D94872":style==2?"#E97596":"#BA4266");
        Brush Lace=>Paint(style==1?"#FFF0F5":style==2?"#FFF4D9":"#E6ECFF");
        void Fabric(int icon,bool active)
        {
            Brush hair=Hair,coat=Coat,lace=Lace;
            dc.DrawRectangle(active?coat:hair,null,new Rect(0,0,48,48));
            if(icon==2){
                    for(int i=0;i<4;i++){
                        At(24,24,1,i*90);
                        Path("M-22 -24H8L2 -3H-3Z",new Brush[]{Hair,Coat,style==2?Paint("#337C78"):ribbon,style==3?coal:accent}[i]);
                        Path("M-20 -18L-2 -3L-5 -14Z",style==3?Coat:style==1?ribbon:gold);
                        Stroke("M-18 -18L-1 -4",active?paper:gold,1.6);
                        Back();
                    }
                return;
            }
                if(icon==0 || icon==1){
                    var baseColor=style==1?Paint("#624482"):style==2?Paint("#E46687"):Paint("#394676");
                    dc.DrawRectangle(baseColor,null,new Rect(0,0,48,48));
                    if(icon==0){
                        Path("M0 0H48V27L24 8L0 27Z",style==2?Hair:Coat);
                        Stroke("M2 25L24 7L46 25",gold,2);
                        Path("M0 33L24 41L48 33V48H0Z",ribbon);
                        Stroke("M0 32L24 40L48 32",gold,2);
                    }else{
                        Path("M30 0H48V36H30Z",style==2?Paint("#297D79"):Coat);
                        Path("M0 31H48V48H0Z",style==3?ribbon:Hair);
                        Stroke("M0 32H48",gold,2);
                    }
                    if(active)Stroke("M0 27L48 4",gold,3);
                    return;
                }


            if(IsNavigation(icon) && icon!=3){
                var deep=style==1?Paint("#583465"):style==2?Paint("#AD455F"):Paint("#354675");
                var sea=style==1?Paint("#159F9B"):style==2?Paint("#2A9384"):Paint("#438FAE");
                dc.DrawRectangle(deep,null,new Rect(0,0,48,48));
                if(icon==4){Path("M0 0H48V17H0Z",Coat);Stroke("M0 17H48",gold,2.4);Stroke("M6 43H42",sea,4);}
                if(icon==5){Path("M0 0H48V24H0Z",sea);Path("M0 0H48V11H0Z",Coat);Stroke("M0 24H48",gold,2.5);}
                if(icon==7){Path("M0 0H48V30H0Z",Coat);Stroke("M0 30H48",gold,3);Stroke("M10 45H38",sea,5);}
                if(icon==12){Path("M0 0H48L24 30Z",Coat);Path("M0 48L24 21 48 48Z",sea);Stroke("M0 2L24 24 48 2",gold,2);}
                if(icon==61){Path("M0 0H48V25H0Z",Coat);Path("M0 24H48V39H0Z",sea);Stroke("M0 23H48",gold,2.4);}
                return;
            }
            if(icon!=3){
                // Thin symbols use broad bands so every turn stays legible at 21 DIP.
                if(style==1){
                    Path("M0 0H48L0 36Z",coat);
                    Path("M0 44L48 9V20L10 48H0Z",ribbon);
                    Stroke("M-2 35L46 0M8 48L48 19",gold,2);
                }else if(style==2){
                    Path("M0 14H48V38H0Z",coat);
                    Path("M0 35H48V48H0Z",Paint("#338D87"));
                    Stroke("M0 17H48M0 32H48",gold,2.6);
                }else{
                    Path("M0 0H48L0 39Z",coal);
                    Path("M0 20L28 0H48L0 38Z",coat);
                    Stroke("M0 43L48 5",gold,11);Stroke("M0 43L48 5",ribbon,7);
                }
                if(active)Stroke("M3 46L46 2",gold,4);
                return;
            }
            // Preserve contrast around the smile, the TV eyes and the play triangle.
            const double seam=33;
            if(style==1){
                Path("M0 6L17 10L10 35L0 39ZM48 5L34 13L39 36L48 37Z",Paint("#775283"));
                Path("M0 33Q24 40 48 31V48H0Z",coat);
                Path("M0 33L12 37L6 46H0ZM48 32L35 37L42 47H48Z",ribbon);
                Stroke("M4 38Q24 47 44 37",gold,2);

            }else if(style==2){
                Path("M0 0H48V14Q28 21 17 12L8 21L0 16Z",Paint("#F1AA7A"));
                Path("M0 13L12 18L15 39H0ZM48 13L36 16L34 38H48Z",coat);
                Path("M0 32L24 37L48 31V48H0Z",Paint("#B74367"));
                Stroke("M9 14L12 36M39 14L36 36M3 41Q24 45 45 39",gold,2);

            }else{
                Path("M0 0H48V18L36 12L32 17L20 11L12 17L0 15Z",Paint("#9CABD8"));
                Path("M0 12L13 16L10 33L0 42ZM48 10L35 16L38 36H48Z",coat);
                Path("M0 31L24 37L48 29V48H0Z",coal);
                Stroke("M14 46L48 21",gold,8);
                Stroke("M14 46L48 21",ribbon,5);

            }
            At(24,seam,1);
            // Tuck both inner collar tips behind the centred pocket-watch bow.
            Path(style == 1
                ? "M-18 -3L-6 0L0 6L-9 4L-9 7L-15 4ZM18 -3L6 0L0 6L9 4L9 7L15 4Z"
                : "M-18 -3L-6 0L0 6L-10 4L-10 7L-15 4ZM18 -3L6 0L0 6L10 4L10 7L15 4Z",lace,ink,1);
            if(style==2)Path("M-7 2L0 4L7 2L4 14H-4Z",paper);
            if(style==3)Path("M-16 -2L-1 4L-9 9ZM16 -2L1 4L9 9Z",coal,gold,1);
            Back();
            if(active)Stroke("M0 18Q24 11 48 18",gold,2.8);
        }
        void Rosette(double x,double y,double size)
        {
            At(x,y,size);
            if(style==1){
                Path("M-4 0L-7 12L0 8L6 12L4 0Z",accent,ink);
                Bow(0,0,1.14,accent,accent);Watch(0,1,.73);
            }else if(style==2){
                Path("M-5 0L-10 10L-2 9L0 14L6 0Z",Paint("#366B62"),gold);
                Bow(0,0,1.1,ribbon,accent);Dot(0,0,3.4,paper,ink);Dot(0,0,2,ribbon);
            }else{
                Path("M-8 -3L-4 10L0 6L4 10L8 -3Z",ribbon,coal);
                Bow(0,-1,.97,Coat,Coat);
                Path("M-4 -6H4L2 0L5 6H-5L-2 0Z",gold,ink);
            }
            Back();
        }
        // Measure only the shared player symbol. Paint both layers with the
        // same transform so hats, ears and plumes can extend beyond it.
        void PlayerLayers(int icon,bool active)
        {
            var body=new DrawingGroup();
            using(var ctx=body.Open())new AnniversaryArt(ctx,style,true).Transport(icon,active);
            var bounds=body.Bounds;
            if(style!=0)
            {
                var reference=new DrawingGroup();
                using(var ctx=reference.Open())new AnniversaryArt(ctx,0,true).Transport(icon,active);
                bounds=reference.Bounds;
            }
            double scale=BodySize/Math.Max(bounds.Width,bounds.Height);
            double x=icon==59?24:bounds.X+bounds.Width/2;
            double y=icon==59?24:bounds.Y+bounds.Height/2;
            dc.PushTransform(new MatrixTransform(scale,0,0,scale,24-x*scale,24-y*scale));
            dc.DrawDrawing(body);
            if(style!=0 && !(icon==57 && active))TransportAccessory(icon);
            dc.Pop();
        }
        Brush Silk => style==0?paper:style==1?Paint("#EF5687"):style==2?Paint("#FF98AE"):Paint("#7C9ADA");
        Brush Band => style==0?paper:style==1?Paint("#45D4C6"):style==2?Paint("#38C5B9"):Paint("#5BD4DD");
        void Transport(int icon,bool active)
        {
            var silk=Silk;
            var band=Band;
            var trim=style==0?paper:Paint("#FFDC8A");
            void Inlay(string path)
            {
                var shape=Geometry.Parse(path);
                dc.DrawGeometry(ink,Edge(ink,5.8),shape);
                dc.DrawGeometry(silk,Edge(paper,3),shape);
                if(style==0)return;
                dc.PushClip(shape);
                dc.DrawRectangle(new ImageBrush(Get(style,101,false,false)),null,new Rect(6,7,36,35));
                Path("M2 29L44 12V27L2 44Z",silk);
                Stroke("M2 41L45 24",trim,3);
                Stroke("M2 46L45 29",band,5);
                dc.Pop();
            }
            void Piping(string path,Brush color,double width=3.3)
            {
                Stroke(path,ink,width+3);Stroke(path,color,width);
            }
            if(icon>=59){
                if(icon==59){
                    Piping("M39 24A15 15 0 0 0 24 9A15 15 0 0 0 9 24A15 15 0 0 0 24 39A15 15 0 0 0 36 33",paper,4.3);
                    Stroke("M12 33A15 15 0 0 0 24 39",band,3.1);
                    Path("M32 18H46L39 28Z",silk,ink,2);

                }
                if(icon==63){
                    Path("M9 14H15L18 9H30L34 14H39Q44 14 44 19V34Q44 39 39 39H9Q4 39 4 34V19Q4 14 9 14Z",coal,ink,6);
                    Path("M9 14H15L18 9H30L34 14H39Q44 14 44 19V34Q44 39 39 39H9Q4 39 4 34V19Q4 14 9 14Z",coal,paper,3.1);
                    Stroke("M6 24V18Q6 15 11 15H15L19 10H25",silk,2.9);
                    Stroke("M28 38H39Q43 38 43 33V28",band,2.8);
                    Dot(24,26,8,band,paper,2.6);Dot(24,26,4.8,coal,ink,1);Dot(26,24,1.9,paper);
                    Dot(37,20,2.3,trim);
                }
                if(icon==62){
                    var rect=new Rect(4,9,40,30);
                    dc.DrawRoundedRectangle(coal,Edge(ink,6),rect,7,7);
                    dc.DrawRoundedRectangle(null,Edge(paper,2.8),rect,7,7);
                    Stroke("M5 21V16Q5 10 11 10H23",silk,2.7);
                    Stroke("M25 38H37Q43 38 43 32V25",band,2.7);
                    var letters=new FormattedText("SC",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),20,paper,1);
                    dc.DrawText(letters,new Point(24-letters.Width/2,23-letters.Height/2));
                }
                return;
            }
            if(icon==56)
            {
                Inlay(active?"M12 11H19V38H12Z M28 11H35V38H28Z":"M13 9L39 24L13 39Z");
            }
            if(icon==57)
            {
                Inlay("M6 19H14L24 10V38L14 29H6Z");
                if(active)Piping("M32 19L42 29M42 19L32 29",paper,3.8);
                else{
                    Piping("M31 18Q37 24 31 30",paper);
                    Piping("M37 12Q48 24 37 36",trim);
                }
            }
            if(icon==58)
            {
                Piping("M8 21V12H18M30 12H40V21M8 28V37H18M30 37H40V28",paper,4);
                Stroke("M8 20V13H15M33 37H40V29",band,2.7);
                Stroke("M32 12H40V19M8 31V37H15",silk,2.7);
            }
            if(icon==54 || icon==55)
            {
                var box=new Rect(6.5,10.5,35,27);
                dc.DrawRoundedRectangle(style==0?coal:Paint("#413648"),Edge(ink,5.6),box,6,6);
                dc.DrawRoundedRectangle(null,Edge(paper,3.3),box,6,6);
                Stroke("M8 28V17Q8 12 13 12H24",silk,3);
                Stroke("M14 36H36Q40 36 40 30V19",band,3);
                if(icon==54){
                    var word=new FormattedText("弹",System.Globalization.CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Microsoft YaHei UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),21,paper,1);
                    dc.DrawText(word,new Point(24-word.Width/2,23.5-word.Height/2));
                    Piping(active?"M30 34L35 39L45 27":"M32 29L43 40M43 29L32 40",active?trim:paper,4);
                }else{
                    Stroke("M13 19H22M28 19H35M13 27H24",paper,3.7);
                    Dot(35,34,8,band,ink,2);
                    At(35,34,1);for(int k=0;k<6;k++){Stroke("M0 -7V-9",trim,4);dc.PushTransform(new RotateTransform(60));}
                    for(int k=0;k<6;k++)dc.Pop();Back();Dot(35,34,4,ink,paper,2);
                }
            }
        }


        void TransportAccessory(int icon){

            var glaze=Paint("#FFDB87");
            if(icon==56){
                if(style==1){
                    At(13,12,.94,-13);
                    Path("M-2 1C-17 -4 -12 -14 -7 -10L0 -3Q4 -17 8 -10Q12 -7 2 2Z",paper,ink,1.6);
                    Stroke("M-8 -7L-3 -2M5 -8L2 -2",Band,2);Dot(0,0,3,Silk,ink);Back();
                }
                if(style==2){At(13,11,.99,-15);Bow(0,0,1.18,Silk,Band);Dot(0,0,2.5,glaze,ink);Back();}
                if(style==3){At(12,14,.84,-12);SearchPlumes();Back();}
            }
            if(icon==59){
                if(style==1)Spark(24,24,1.25,glaze);
                if(style==2){
                    for(int j=0;j<5;j++){At(24,24,1,72*j);Dot(0,-4.1,3.35,Silk);Back();}
                    Dot(24,24,2.7,glaze,ink,1.05);
                }
                if(style==3){Path("M24 15L30 24 24 33 18 24Z",Band,paper,1.4);Path("M24 18V30L20 24Z",Silk);}
            }
            if(icon==57){
                if(style==1){At(6,30,.99,-12);Path("M-5 -10L-1 0 2 -1 -1 9 8 -3 3 -2 6 -10Z",glaze,ink,1.5);Back();}
                if(style==2){
                    At(6,30,.78,14);Path("M-5 -4L-12 -6V6L-5 4M5 -4L12 -6V6L5 4",Band,ink,1.5);
                    Dot(0,0,7,Silk,ink);Stroke("M-3 4L1 -5M1 5L4 -2",paper,2.5);Back();
                }
                if(style==3){Stroke("M7 34V21L15 23",ink,5);Stroke("M7 34V21L15 23",glaze,2.8);Dot(3,34,4.7,glaze,ink);}
            }
            if(icon==54){
                if(style==1){Stroke("M-1 9H8M-5 15H5",ink,5);Stroke("M-1 9H8M-5 15H5",Band,2.7);}
                if(style==2){Dot(5,10,5,Silk,ink);Dot(13,5,3.4,paper,ink);Dot(4,9,1.7,paper);}
                if(style==3){Path("M11 37L5 45 22 37Z",Band,ink,1.6);}
            }
            if(icon==63){
                At(24,26,1);
                for(int j=0;j<6;j++){
                    Path("M-5 -4L0 -7 5 -5 0 -2Z",j%2==0?Silk:Band);
                    dc.PushTransform(new RotateTransform(60));
                }
                for(int j=0;j<6;j++)dc.Pop();Back();
                if(style==1)Stroke("M35 10L40 4 M41 13L48 11",glaze,2.4);
                if(style==2){Path("M5 14L8 6H15L13 14Z",Silk,ink);Stroke("M9 10H13",paper,1.5);}
                if(style==3){Stroke("M17 8L21 4H28L32 8",Band,2.2);}
            }
            if(icon==62){
                At(38,10,.92,16);
                if(style==1){Path("M-7 -9H7V9H-7Z",paper,ink,1.8);Path("M0 -6L4.5 0 0 6 -4.5 0Z",accent);}
                if(style==2){Path("M-10 -6H10L8 0 10 6H-10L-8 0Z",glaze,ink);Stroke("M-3 -5V5",accent,2);Dot(3,0,2,accent);}
                if(style==3){Path("M-10 -6L-4 -1 0 -9 4 -1 10 -6 7 6H-7Z",glaze,ink);Dot(0,1,2.2,Coat);}
                Back();
            }
            if(icon==58){
                if(style==1)Stroke("M11 8L16 8M32 41H37",glaze,2);
                if(style==2){Dot(8,12,2.6,glaze);Dot(40,37,2.6,glaze);}
                if(style==3){Path("M8 12L15 12 8 19ZM40 37H33L40 30Z",Band);}
            }
        }
        void NavigationAccessory(int id,bool active){
            var dark=style==1?Hair:style==2?Paint("#B74966"):Paint("#3B4874");
            var secondary=style==1?ribbon:style==2?Paint("#26897F"):Paint("#4297A8");
            switch(id){
                case 0: At(style==3?20:16,16,.57,-14);Hat();Back();break;
                case 1:
                    At(37,8,1);
                    if(style==1){Dot(0,0,5.7,accent,paper,2);Dot(-1,-1,1.6,paper);}
                    if(style==2){Stroke("M-7 2V-1M-1 2V-6M5 2V-3",paper,5.6);Stroke("M-7 2V-1M-1 2V-6M5 2V-3",secondary,3.6);}
                    if(style==3){Path("M-9 -4H-4L2 0 -4 5H-9L-3 0ZM0 -4H5L11 0 5 5H0L6 0Z",ribbon,paper,1);}
                    Back();break;
                case 2: Dot(24,24,4.3,gold,ink);Dot(24,24,2.1,paper);break;
                case 4:
                    Path("M29 42L42 29V42Z",gold,dark,1.3);Path("M28 40L39 29H28Z",Lace,dark,1.3);
                    if(style==1)Stroke("M13 27L17 31 24 23",accent,3);
                    if(style==2)Dot(19,27,4.6,accent,gold,1.6);
                    if(style==3)Stroke("M13 25H22M13 31H18",secondary,2.5);break;
                case 5:
                    if(style==1){Path("M18 20H30V34L24 38 18 34Z",gold,ink);Dot(24,26,2.7,ink);Stroke("M24 27V32",ink,2.2);}
                    if(style==2){Stroke("M33 23L43 13",dark,4.5);Dot(42,14,4.6,accent,ink);}
                    if(style==3){At(36,28,1,-27);Stroke("M0 -1V12H4M0 7H4",ink,5);Stroke("M0 -1V12H4M0 7H4",gold,3);Dot(0,-4,6,gold,ink);Dot(0,-4,2.7,dark);Back();}
                    break;
                case 7:
                    if(style==1)Stroke("M15 17V25M33 12V20",gold,2.5);
                    if(style==2){Path("M13 26Q4 17 12 15Q17 16 13 26M35 26Q44 17 36 15Q31 16 35 26",accent,dark,1.1);}
                    if(style==3){Path("M7 22L17 14 16 21 9 26ZM41 22L31 14 32 21 39 26Z",secondary);}
                    break;
                case 12:
                    if(style==1){Dot(24,25,6.7,accent,ink);Dot(24,25,4.3,accent,gold,1.4);}
                    if(style==2){Path("M24 31Q10 21 20 19L24 22L28 19Q38 21 24 31",accent,dark,1.3);}
                    if(style==3){At(24,25,1);Path("M-7 -2L-3 -6H3L7 -2 0 6Z",gold,ink);Path("M-4 -2H4L0 4Z",Coat);Back();}
                    break;
                case 61:
                    At(23,12,.9);
                    if(style==1){Path("M-8 0L-6 -7H6L8 0Z",gold,ink);Stroke("M-4 -4H4",ink,1.9);}
                    if(style==2){Path("M0 -1V-14H15L10 -10 15 -6H0",Coat,ink);Stroke("M3 -10H8",paper,1.7);}
                    if(style==3){Path("M0 0Q-8 -4 -10 -10Q-4 -10 0 -6Q4 -10 10 -10Q8 -4 0 0Z",secondary,ink);Dot(0,-2,2,gold);}
                    Back();break;
            }
        }
        void Ornament(int icon,bool active)
        {
            if (icon == 53)
            {
                At(24, 34, .94, -8);
                Hat();
                Back();
                return;
            }
            if(IsNavigation(icon)){NavigationAccessory(icon,active);return;}
            if(icon==48 || (icon>=54 && icon<=59)){
                bool search=icon==48 || icon==54;
                At(icon==7?10:14,12,search?.42:.48,-14);Hat();Back();
                if(icon==48){
                    // RootPage's 23-DIP lens joins the handle at (14.25, 14.25).
                    const double joint=14.25*48/23;
                    At(joint,joint,1);
                    if(style==1)Watch(0,0,.69);
                    else if(style==2)SearchBow();
                    else SearchPlumes();
                    Back();
                    if(active)Spark(38,10,.8,gold);
                    return;
                }
                var xx=search?9:icon==59?10:37;
                if(style==1)Watch(xx,34,.72);
                else if(style==2)Bow(xx,34,.64,ribbon,paper);
                else {At(xx,37,.61,24);Feather();Back();Spark(xx-3,36,.75,gold);}
                if(active)Spark(38,10,.8,gold);
                return;
            }
            // Keep the calendar date, player controls and status marks clear.
            var (x,y)=icon switch {
                1=>(37,37),2=>(39,11),4=>(39,38),5=>(11,35),6=>(39,37),
                7=>(39,12),8=>(10,36),9=>(38,11),10=>(38,36),11=>(11,34),
                12=>(34,13),13=>(37,11),14=>(35,14),48=>(36,9),52=>(36,11),
                53=>(34,13),54=>(10,10),55=>(9,9),_=>(38,10)
            };
            double size=icon==7 || icon==48 || icon==53 || icon==54 || icon==55 ? .74 : 1;
            At(x,y,size,icon==5 || icon==10 ? 12 : -12);
            if(style==1)
            {
                if(icon==2 || icon==9 || icon==52){
                    Path("M-1 4Q-12 -7 -7 -8Q-3 -9 0 1Q3 -11 7 -9Q12 -6 2 4Z",paper,ink,1.5);
                    Stroke("M-6 -5L-2 1M6 -6L2 1",ribbon,1.9);
                    Dot(0,3,3.4,accent,ink);
                }
                else if(icon==4 || icon==5 || icon==6 || icon==8 || icon==12 || icon==53)
                    Watch(0,0,.8);
                else
                {
                    Path("M-6 0L-1 -7L4 0L-1 7Z",accent,ink,1.35);
                    Path("M1 2L5 -3L9 2L5 7Z",ribbon,paper,1.1);
                }
            }
            else if(style==2)
            {
                if(icon==1 || icon==4 || icon==9 || icon==11 || icon==13 || icon==48 || icon==53)
                {
                    Stroke("M1 3V-7L7 -5",ink,4);
                    Stroke("M1 3V-7L7 -5",gold,2);
                    Dot(-2,3,4.4,accent,ink);
                }
                else Bow(0,0,.77,ribbon,accent);
            }
            else
            {
                if(icon==2 || icon==5 || icon==8 || icon==11 || icon==12 || icon==52)
                {
                    At(3,3,.66,26);Feather();Back();
                    At(3,3,.55,-14);Feather();Back();
                    Dot(3,3,2.5,gold,ink);
                }
                else
                {
                    Path("M0 -8L2 -2L7 0L2 2L0 8L-2 2L-7 0L-2 -2Z",gold,ink,1.5);
                    Dot(0,0,2.3,ribbon);
                }
            }
            Back();
            if(active && icon>=8 && icon<=10)Spark(12,9,.9,gold);
        }
    }
}
