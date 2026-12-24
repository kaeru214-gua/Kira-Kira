using System;
using System.Windows;
using System.Windows.Media;
using System.Collections.Generic;
using static System.Math;

namespace kirakira.WPF.Controls
{
    // Drawing coordinates are relative to the eyes. The shared floor is y=250.
    internal sealed class GreetingCel
    {
        readonly DrawingContext d;
        readonly int id;
        readonly double t;
        const double rad=PI/180;
        readonly bool bella,diana,eileen;
        static readonly Brush castShadow=B("660F0922");
        static Brush B(string s){var b=(Brush)new BrushConverter().ConvertFromString("#"+s);b.Freeze();return b;}
        static readonly Brush black=B("21141C"),ivory=B("FFF7EC"),skin=B("FFF1E7"),white=B("FFFFFF"),pink=B("FA809B"),red=B("D54767"),mint=B("53BBB6"),sea=B("206D77"),gold=B("FFCD78"),cream=B("FFECC4"),gray=B("DCCDCB"),boot=B("463744"),tan=B("BD7959");
        readonly Brush hair,dark,glow;
        static readonly Brush[] shades={B("583472"),B("FFAE88"),B("F4E9E9"),B("371D50"),B("D97860"),B("C9B4C4"),B("784D91"),B("FFD1A7"),white};
        [ThreadStatic] static Dictionary<string,Geometry> paths;
        [ThreadStatic] static Dictionary<(Brush,double),Pen> pens;
        static Pen P(double width,Brush color=null){
            if(width<=0)return null;
            pens??=new Dictionary<(Brush,double),Pen>();
            var key=(color??black,width);
            if(!pens.TryGetValue(key,out var pen)){
                pen=new Pen(key.Item1,width){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
                pen.Freeze();pens[key]=pen;
            }
            return pen;
        }
        void Path(string s,Brush b,double w=4,Brush edge=null){
            paths??=new Dictionary<string,Geometry>();
            if(!paths.TryGetValue(s,out var g)){g=Geometry.Parse(s);g.Freeze();paths[s]=g;}
            d.DrawGeometry(b,P(w,edge),g);
        }
        void E(double x,double y,double rx,double ry,Brush b,double w=0)=>d.DrawEllipse(b,P(w),new Point(x,y),rx,ry);
        void L(double x,double y,double a,double b,double w,Brush c=null)=>d.DrawLine(P(w,c),new Point(x,y),new Point(a,b));
        void At(double x,double y,double angle=0,double sx=1,double sy=1){
            double a=angle*rad,c=Cos(a),s=Sin(a);
            d.PushTransform(new MatrixTransform(c*sx,s*sx,-s*sy,c*sy,x,y));
        }
        void Pop()=>d.Pop();
        static double S(double p){p=Max(0,Min(1,p));return p*p*(3-2*p);}
        double Cue(double start,double end)=>S((t-start)/(end-start));
        double Bell(double a,double b)=>Sin(PI*Cue(a,b));
        double Hold(double a,double b,double c,double e)=>Cue(a,b)-Cue(c,e);
        void Bow(double x,double y,double size,Brush color,double angle=0,bool clock=false){
            At(x,y,angle,size,size);
            Path("M-5 3L-12 22L-4 19L0 23L4 9L10 21L16 18L6 1Z",color,3);
            for(int n=-1;n<=1;n+=2){
                At(0,0,0,n);
                Path("M0 0Q24 -20 21 -4Q25 19 3 5Z",color,3.3);
                L(5,1,12,-1,2.5,red);Pop();
            }
            E(0,0,8,8,gold,3);
            if(clock){E(0,0,5,5,white);L(0,-3,0,1,2);L(0,1,2,2,2);}
            else E(0,0,4,4,mint);
            Pop();
        }
        void Hat(double swing){
            if(bella){
                At(-6,-99,-10+swing);
                E(0,0,84,19,boot,6);
                E(0,-3,78,14,null,2.6);
                for(int j=-3;j<=3;j++){double x=j*19;L(x-1,7-x*x/410,x+1,12-x*x/410,2.7,gold);}
                Path("M-41 -5L-49 -56Q-6 -71 49 -56L42 -5Q5 6 -41 -5Z",pink,5);
                for(int j=-3;j<=3;j++){At(j*12,-49+.11*j*j);Path("M-6 0L0 -6L6 0L0 6Z",ivory,0);Pop();}
                Path("M-45 -17Q0 -9 45 -17L43 -4Q0 5 -43 -4Z",mint,3);
                Path("M-37 -12Q-62 -81 -96 -43Q-114 2 -72 -26L-53 -8Z",ivory,5);
                Path("M-67 -32Q-52 -30 -43 -12L-54 -11Z",mint,1);
                Path("M32 -14Q34 -61 79 -70Q87 -29 48 -7Z",ivory,5);
                Path("M43 -17Q52 -52 72 -57Q71 -29 43 -17Z",mint,2);
                Path("M-10 -32L12 -43L24 -24L2 -15Z",boot,3);
                E(7,-29,5,5,gold);E(42,-13,13,12,white,4);Pop();
            }else if(diana){
                At(0,-97,3+swing);
                Path("M-2 -47C-2 -81 45 -98 48 -70Q34 -74 26 -62L35 -62Q21 -47 -2 -47Z",ivory,5);
                Path("M-35 -47H35V-2Q0 6 -35 -2Z",mint,5);
                Path("M-14 -47H14V0H-14Z",pink,2);
                E(0,-48,36,6,gold,4);E(0,-54,7,7,gold,3);
                L(-33,-2,33,-2,7);L(-33,-2,33,-2,3.5,gold);
                for(int j=-3;j<=3;j+=2){
                    L(j*11,-46,j*11,-3,3,gold);
                    E(j*11,-46,4,4,gold,2);E(j*11,-3,4,4,gold,2);
                }
                Path("M0 -36Q2 -25 9 -24Q1 -23 0 -12Q-2 -23 -9 -24Q-1 -25 0 -36Z",ivory,0);Pop();
            }else{
                At(-15,-92,-15+swing);
                for(int j=-5;j<=5;j++)E(j*14,12-j*j*.31,11,9,boot,3);
                E(0,0,87,16,gold,5);E(0,-1,74,11,boot);
                Path("M-47 -5L-49 -52L0 -73L49 -52L47 -5Q0 4 -47 -5Z",red,5);
                Path("M-46 -48Q-30 -45 -24 -34Q-11 -46 0 -35Q12 -48 25 -36L46 -48L45 -18H-45Z",pink,0);
                Path("M-47 -16H47V-5Q0 4 -47 -5Z",ivory,2);
                for(int j=-3;j<=3;j++){At(j*12,-9);Path("M-4 0L0 -4L4 0L0 4Z",sea,0);Pop();}
                Path("M0 -86L5 -79L14 -77L8 -70L9 -61L0 -65L-9 -61L-8 -71L-14 -77L-5 -79Z",gold,4);
                Path("M-43 -15Q-64 -84 -100 -54Q-81 -57 -67 -36Q-98 -54 -103 -29Q-73 -35 -53 -6Z",ivory,4);
                Bow(-48,-14,.74,sea,-4);Pop();
            }
        }
        void BackHair(double swing){
            At(0,-6,swing);
            Path("M-88 0C-90 -143 83 -145 89 -3Q94 60 111 86Q121 119 91 121L93 105Q76 145 33 119H-39Q-88 141 -92 105L-95 122Q-127 113 -105 77Q-91 51 -88 0Z",hair,6);
            Path("M-72 -4Q-60 63 -94 99Q-75 101 -72 87Q-77 118 -35 114H45Q68 119 84 92L96 104Q74 64 69 -5Z",dark,0);
            if(eileen){
                Path("M72 40C140 37 102 104 124 103Q103 127 80 104Q96 89 72 58Z",hair,5);
                Bow(82,47,.8,pink,17);
            }
            Pop();
        }
        void Head(double swing){
            Path("M-87 1C-96 -135 93 -130 87 2L63 14L-70 14Z",hair,0);
            Path("M-70 -25Q-74 49 -22 49Q63 58 68 12L69 -43Q-7 -115 -70 -25Z",skin,5);
            for(int n=-1;n<=1;n+=2){
                double blink=Max(Bell(2.62+id*.16,2.76+id*.16),Bell(7.23+id*.12,7.39+id*.12));
                double ry=17-14*blink;
                d.DrawRoundedRectangle(black,null,new Rect(n*29-7,-ry,14,2*ry),7,7);
            }
            if(eileen){
                Path("M-81 16Q-70 -49 -13 -56C-9 -14 54 -2 85 -40Q111 -57 87 -54Q72 -104 0 -96Q-89 -105 -81 16Z",hair,5);
                Path("M-10 -78Q6 -19 72 -36Q20 -9 -10 -78Z",dark,0);
                Path("M8 -73Q38 -74 59 -56Q28 -56 8 -73Z",glow,0);
                E(70,29,5,12,gold,3);
            }else{
                Path(bella?"M-78 1Q-75 -45 -24 -55L-43 -31Q-4 -27 21 -57Q33 -33 71 -18L82 17Q104 -91 8 -100Q-93 -101 -78 1Z":"M-83 0Q-81 -13 -62 -19Q-33 -22 -20 -53Q-10 -24 17 -24L11 -40Q36 -33 37 -54Q52 -21 84 -18Q93 -96 0 -103Q-87 -99 -83 0Z",hair,5);
                Path("M-60 -68Q-35 -59 -12 -72Q-39 -43 -60 -68ZM8 -74Q31 -63 47 -65Q27 -49 8 -74Z",glow,0);
                if(bella){
                    for(int n=-1;n<=1;n+=2){
                        At(0,0,0,n);
                        Path("M69 -24Q62 42 39 47Q80 54 80 1",hair,4);
                        Pop();
                    }
                    Path("M47 -33L53 -72L63 -73L79 -39L70 -36L66 -44L56 -42L55 -33Z",gold,3);
                    E(60,-54,3,5,red);
                }else{
                    At(-61,-57,12);
                    const string clef="M-6 23C7 36 12 7 5 -6C-12 -48 29 -28 1 -10C-26 6 3 21 7 6Q6 -3 -3 3";
                    Path(clef,null,9);Path(clef,null,5,gold);Pop();
                }
            }
            Hat(swing*.48);
        }
        void Boot(int side,double kick,double dip){
            // The knee stays under the hem. The boot, cuff and shin use one local axis.
            At(side*24,157+dip*.29,-side*45*kick,side,1);
            double lift=dip*.29;
            At(0,-lift);
            Path("M-18 -24L16 -24L15 62H-15Z",skin,5);
            Path("M-16 5H16V43H-16Z",ivory,3);
            if(eileen){
                Path("M-17 22H17V64Q29 68 25 91H-17Z",boot,5);
                Path("M-19 21L0 27L19 21V35L0 41L-19 35Z",gold,4);
                Path("M0 21L7 32L0 43L-7 32Z",pink,3);
                L(0,43,0,74,3,gold);
                Path("M-14 81Q0 66 22 81",null,4,gold);
            }else{
                Path("M-18 37H17V64Q26 68 23 91H-18Z",bella?ivory:tan,5);
                Path("M-20 36H19V47H-20Z",pink,4);
                if(bella)Path("M-20 19Q-12 11 0 18Q12 11 20 19L17 27H-17Z",white,3);
                else Path("M0 5L6 13L0 21L-6 13Z",mint,0);
                for(int j=0;j<3;j++){
                    double y=45+j*8;
                    L(-8,y,8,y+9,3,bella?tan:gold);L(8,y,-8,y+9,3,bella?tan:gold);
                }
                Path("M-16 85Q0 60 22 79L23 90H-17Z",bella?boot:cream,3);
                E(0,41,4,4,gold,2);
            }
            L(-17,90,21,90,5);Pop();Pop();
        }
        void Tail(double swing){
            if(eileen){
                Path("M-33 88L-87 172L-70 209L0 142L70 209L87 172L33 88Z",sea,5);
                Path("M-34 95Q-72 120 -88 175L-20 140H20L88 175Q70 118 33 95Z",red,5);
                Path("M-84 168L-35 144M84 168L35 144",null,5,gold);
            }else for(int n=-1;n<=1;n+=2){
                At(n*37,104,swing,n,1);
                Path("M-9 4Q23 38 31 90Q59 100 46 62L7 0Z",bella?pink:white,4);
                if(bella){
                    Path("M35 85L29 110H45L39 85Z",gold,3);
                    E(38,84,11,11,white,4);
                }else E(40,79,4,6,black);
                Pop();
            }
        }
        void Suit(double sway){
            Path("M-43 51Q-4 39 43 51L33 105L49 133H-49L-33 105Z",eileen?red:ivory,5);
            if(eileen){
                Path("M-45 125H42L46 161H8L0 141L-8 161H-44Z",ivory,5);
                Path("M-39 126H39L41 137H-40Z",boot,3);
                E(-21,132,7,7,gold,3);
                Path("M-30 75L0 109L27 75L24 119L0 128L-25 117Z",white,3);
                Path("M-42 104L34 56L42 69L-38 123Z",mint,4);
                Path("M-47 105L-29 105L-36 125L-41 115L-54 113Z",gold,3);
            }else{
                At(0,101,sway);
                Path("M-26 4L-84 53Q-75 69 -58 62Q-48 76 -31 67Q-13 79 0 69Q14 78 29 68Q46 77 60 62Q78 69 85 52L26 4Z",bella?pink:white,5);
                for(int j=-3;j<=3;j++)L(j*18,46-Abs(j)*2,j*22,62-Abs(j)*2,2,gray);
                Path("M-32 -3L-78 41Q0 75 78 41L32 -3Z",bella?mint:pink,5);
                Path("M-23 -2L-47 49Q0 62 47 49L23 -2Z",bella?pink:ivory,3);
                if(bella){
                    Path("M-21 0L-4 21L-24 49L-40 27Z",mint,2);
                    L(-36,22,-10,29,2,gold);
                    Path("M-37 -5L-50 12Q-31 23 -21 10Q0 22 21 10Q39 23 50 12L37 -5Z",ivory,4);
                    Bow(32,12,1.06,white,12,true);
                }else{
                    Path("M-74 37Q0 68 74 37",null,4,gold);
                    for(int n=-1;n<=1;n+=2){L(n*36,2,n*50,45,3,gold);E(n*23,25,4,4,gold,2);E(n*29,39,4,4,gold,2);}
                }
                Pop();
                if(bella){
                    Path("M-21 55L-12 96H12L20 55Z",pink,3);
                    Path("M-38 91Q0 96 38 91V103H-38Z",boot,4);
                    for(int j=-2;j<=2;j++)E(j*14,98,2.4,2.4,gold);
                }
            }
            Path("M-39 49Q-31 62 -33 72Q-20 84 -10 78Q0 88 10 78Q23 85 34 71L39 48Z",white,4);
            for(int j=-2;j<=2;j++)L(j*9,59,j*13,75,2,gray);
            if(bella)Bow(0,54,1.15,red,0,true);
            if(diana){
                E(0,54,10,10,gold,3);E(0,54,6,6,mint);
                Path("M18 78L-8 104L9 109L21 91L26 121L42 113L32 78Z",sea,3);
                E(25,78,11,11,pink,3);E(25,78,5,5,cream);
            }
            if(eileen){
                Path("M-43 48L-30 75L0 56L30 75L43 48Z",boot,4);
                Bow(0,53,.8,red);
                Path("M-7 46H7L2 55L7 63H-7L-2 55Z",gold,2);
                E(35,73,10,10,gold,3);E(35,73,5,5,tan);
            }
        }
        void Palm(double amount){
            var fill=eileen?red:ivory;
            // Draw all fingers with a common palm, flexing continuously to a fist.
            for(int pass=0;pass<2;pass++){
                Brush c=pass==0?black:fill;
                double rim=pass==0?7:0;
                E(0,-3,13+rim*.5,12+rim*.5,c);
                for(int j=0;j<4;j++){
                    double x=(j-1.5)*6.1;
                    L(x,-7,x*(1+amount*.73),-10-(j==1?15:j==2?13:j==0?10:7)*amount,6+rim,c);
                }
                L(-9,-3,-12-7*amount,-6-4*amount,8+rim,c);
            }
        }
        void Arm(int side,double lift,double reach,double wave){
            // Local +Y follows each bone, so sleeve and cuff share the wrist joint.
            double upper=32+22*lift+72*reach,lower=49+120*lift-20*reach+wave;
            double a=upper*rad;
            Brush cloth=eileen?red:ivory;
            At(side*38,59,0,side);
            At(0,0,-upper);
            Path("M-13 0Q-7 -14 11 -6Q16 0 13 15L12 43Q0 56 -12 43Z",cloth,4.5);
            Path("M-10 7Q-2 12 10 6V11Q1 18 -10 13Z",eileen?gold:gray,0);
            Path("M-11 15L-4 43H-11Z",eileen?pink:gray,0);Pop();
            At(41*Sin(a),41*Cos(a),-lower);
            Path("M-12 0Q0 -13 12 0L14 38H-14Z",cloth,4.5);
            Path("M-9 5Q-4 18 -5 31H-11Z",eileen?pink:gray,0);
            At(0,55,lower+45*(1-lift)+wave*.6+reach*8);
            Palm(Max(reach,Max(0,lift-Cue(2.5,2.9))));Pop();
            Path("M-15 32H15Q20 39 15 46H-15Q-20 39 -15 32Z",eileen?mint:ivory,4);
            if(diana)L(-13,39,13,39,2.5,gold);
            else E(0,39,3.8,3.8,eileen?white:gold,1.5);
            Pop();Pop();
        }
        GreetingCel(DrawingContext context,int who,double time){
            d=context;id=who;t=time;bella=id==0;diana=id==1;eileen=id==2;
            hair=shades[id];dark=shades[id+3];glow=shades[id+6];
        }
        internal static void Draw(DrawingContext d,double time){
            for(int n=0;n<3;n++)new GreetingCel(d,n,time).Pose();
        }
        void Pose(){
            double delay=bella?0:diana?.15:.25;
            double greet=Hold(1+delay,1.44+delay,2.44,2.95);
            double gather=Hold(2.58+delay,3.33+delay,6.92,7.67);
            double fan=Hold(3.92,4.46,6.67,7.32);
            double kick=bella?0:Hold(4.14,4.62,6.58,7.16);
            double x=bella?640:diana?333:947;
            double size=bella?.96:diana?.918:1.00;
            double beat=Max(0,1-Pow((t-4.34)/.24,2));
            double bounce=4*Bell(3.81,4.1)+4*Bell(4.58,4.84)+2*Sin(4*t+delay);
            double lean=(diana?-1:eileen?1:0);
            double shift=-lean*kick*10;
            double tilt=lean*4*fan+3*Sin(t*4+id)*greet+Bell(7.76,9.12)*(eileen?-6:6);
            double drag=Sin(4*t+id)*2+6*Bell(4.3,4.84)-4*Bell(4.85,5.3);
            E(x,593,97-19*beat,10-4*beat,castShadow);
            At(x+shift,592-22*beat,0,size,size);
            At(0,-250);
            At(0,bounce,tilt*.42);
            BackHair(drag*.46);Tail(drag);Pop();
            Boot(-1,diana?kick:0,bounce);Boot(1,eileen?kick:0,bounce);
            At(0,bounce,tilt*.42);
            Suit(drag*.65);
            At(0,0,tilt+Sin(t*3)*1.1);
            Head(drag);Pop();
            for(int n=-1;n<=1;n+=2){
                double lead=n==(diana?-1:1)?greet:0;
                Arm(n,Max(lead,gather),Max(lead*.69,fan),lead*16*Sin(13*t)+fan*4*Sin(t*7+n));
                At(0,0,0,n);
                Path("M26 53L39 50L49 63Q42 73 32 74Z",eileen?red:ivory,3);
                if(!eileen)L(33,57,39,67,2,gray);
                Pop();
            }
            if(diana){
                for(int n=-1;n<=1;n+=2){
                    At(n*38,49,drag-6*n);
                    Path("M-3 0Q-15 16 -5 34Q13 23 6 3Z",hair,3);
                    Bow(0,0,.68,n<0?mint:pink);
                    Pop();
                }
            }
            if(bella)Bow(0,59,1.04,red,0,true);
            if(eileen)Path("M-7 50H7L2 59L7 67H-7L-2 59Z",gold,2);
            Pop();Pop();Pop();
        }
    }
}