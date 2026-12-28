using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
namespace kirakira.WPF.Controls
{
    // The lettering and ornament are separate layers so no accessory replaces a letter.
    internal sealed class AnniversaryArt
    {
        private static readonly Dictionary<(int,int,bool,bool),DrawingImage> Cache=new();
        internal static DrawingImage Get(int theme,int icon,bool dark,bool active)
        {
            var key=(theme,icon,dark,active);
            if(Cache.TryGetValue(key,out var image))return image;
            var group=new DrawingGroup();
            using(var dc=group.Open()){
                var art=new AnniversaryArt(dc,theme,dark);
                bool logo=icon==60;
                var box=new Rect(0,0,logo?216:48,logo?88:48);
                dc.DrawRectangle(Brushes.Transparent,null,box);
                group.ClipGeometry=new RectangleGeometry(box);
                if(logo)art.Word();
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
                Path("M0 0H48V18L36 12L32 17L20 11L12 17L0 15Z",lace);
                Path("M0 12L13 16L10 33L0 42ZM48 10L35 16L38 36H48Z",coat);
                Path("M0 31L24 37L48 29V48H0Z",coal);
                Stroke("M14 46L48 21",gold,8);
                Stroke("M14 46L48 21",ribbon,5);

            }
            At(24,seam,1);
            Path("M-18 -3L-6 0L0 6L-10 4L-10 7L-15 4ZM18 -3L6 0L0 6L10 4L10 7L15 4Z",lace,ink,1);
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
        void Ornament(int icon,bool active)
        {
            if (icon == 53)
            {
                At(24, 34, .94, -8);
                Hat();
                Back();
                return;
            }
            if(icon==0 || icon==3 || icon==1 || icon==2){
                if(icon==2){
                    Dot(24,24,3.6,gold,ink,1);
                    Dot(24,24,1.8,style==2?ribbon:Coat);
                    if(style==1) Watch(18,10,.53);
                    else if(style==2) Bow(18,10,.52,ribbon,paper);
                    else Spark(18,10,.9,gold);
                    return;
                }
                if(icon!=1){
                    At(style==3?19:15,icon==3?16:17,style==3?.57:.56,-13);Hat();Back();
                    if(style==2){
                        Bow(9,30,.51,ribbon,paper);Bow(39,30,.51,accent,paper);
                    }else if(style==1){
                        Path("M35 16L38 10L41 17L38 20Z",gold,ink,1);
                    }else{
                        Spark(38,17,.86,gold);Dot(41,21,1.45,paper,ink,1);
                    }
                }
                if(icon==1 && style!=2){ At(12,11,.4,-15);Hat();Back(); }
                if(icon==1 && style==2){ At(35,11,.4,12);Hat();Back(); }
                if(icon==0){Rosette(36,33,.48);return;}                Rosette(icon==1?24:style==3?29:24,icon==1?34:39,icon==1?.43:.67);
                return;
            }
            if(icon==61){
                At(12,12,.46,-15);Hat();Back();
                if(style==1)Watch(35,33,.74);
                else if(style==2)Bow(35,33,.72,ribbon,paper);
                else {At(36,36,.65,24);Feather();Back();Spark(34,35,.7,gold);}
                Dot(24,29,2.5,gold,ink,1);
                if(active)Spark(39,9,.75,gold);
                return;
            }
            if(icon==6 || icon==7 || icon==12 || icon==13 || icon==14 || icon==48 || (icon>=54 && icon<=59)){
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
