using System.Windows;
using System.Windows.Media;

namespace kirakira.WPF.Controls
{
    internal sealed partial class AnniversaryArt
    {
        // ClientMine is a 26-unit template centred inside the original 34-unit
        // fabric and 44-unit accessory drawings. Use the same ink width and
        // centre as NavigationBody.Fit, without fitting individual accessories.
        internal const double ProfileSize = 44;
        const double ProfileScale = BodySize / 20.223;
        const double FaceLeft = 17 - (4 + 13.4815) * ProfileScale;
        const double FaceTop = 17 - (4 + 13.709327) * ProfileScale;
        internal static readonly Rect ProfileFabric = new Rect(FaceLeft, FaceTop, 34 * ProfileScale, 34 * ProfileScale);

        internal static Rect ProfileBounds(int theme)
        {
            // The drum and carousel drawings place the template 0.46 units left.
            double inset = theme == 1 ? 5 : 5 - .46;
            return new Rect(FaceLeft - inset * ProfileScale, FaceTop - 5 * ProfileScale,
                            ProfileSize * ProfileScale, ProfileSize * ProfileScale);
        }

        // Map the midpoint between the eyes into each hat drawing's coordinates.
        double ProfileBowCenter => (17 - ProfileBounds(style).X) / ProfileScale;

        internal static Geometry ProfileClip(int theme)
        {
            var bounds = ProfileBounds(theme);
            Geometry clip = theme == 1
                ? new RectangleGeometry(new Rect(0, 15.45, 44, 28.55))
                : Geometry.Parse("M0 15.45H44V27H32.3Q31.9 30.99 28.32 30.99L22 33L15.68 30.99Q12.1 30.99 11.7 27H0Z").Clone();
            clip.Transform = new MatrixTransform(ProfileScale, 0, 0, ProfileScale, bounds.X, bounds.Y);
            clip.Freeze();
            return clip;
        }

        void Profile(bool dark)
        {
            switch (style)
            {
                case 1: BellaProfile(); break;
                case 2: DianaProfile(dark); break;
                case 3: EileenProfile(); break;
            }
        }

        void BellaProfile()
        {
            Brush ink=Paint("#402643");
            Brush brim=Paint("#30253C");
            Brush pink=Paint("#F4487E");
            Brush rose=Paint("#BE265B");
            Brush ivory=Paint("#FFFAF2");
            Brush aqua=Paint("#18BABB");
            Brush gold=Paint("#F3B751");
            // Top hat. The left ear folds over the other side of the crown.
            dc.PushTransform(new TranslateTransform(20.95,17.96));
            dc.PushTransform(new RotateTransform(-12));
            Path("M-10.52 .02 C-10.29 -1.8 -5.2 -2.09 0 -2.09 C5 -2.09 10.52 -1.87 10.59 .05 C10.7 2.46 -10.62 2.62 -10.52 .02Z",brim,brim,.54);
            Stroke("M-9.81 .08C-9.51 1.98 9.59 1.67 9.89 .03",gold,.42);
            Path("M-6.6 -7.98 Q0 -9.55 6.6 -7.98L5.3 0Q0 1.15 -5.3 0Z",pink,ink,.65);
            Path("M-5.86 -2.5 Q0 -1.45 5.86 -2.5L5.3 0Q0 1.15 -5.3 0Z",aqua,ink,.45);
            Path("M-4.2 -6.35L-2.95 -7.52 -1.7 -6.35 -2.95 -5.18 Z M-1.5 -6.35L-.25 -7.52 1 -6.35 -.25 -5.18Z M1.2 -6.35L2.45 -7.52 3.7 -6.35 2.45 -5.18Z",ivory);
            Path("M-4.55 -1.95Q-6.86 -3.9 -8.05 -7.92 Q-6.8 -11.2 -5.3 -9.1 Q-3.65 -6.5 -3.02 -1.9Z",aqua,ink,.68);
            Stroke("M-6.45 -8.86Q-4.59 -7.1 -3.48 -2.55",ivory,1.04);
            dc.PushTransform(new RotateTransform(10,-6.13,-8.92));
            Path("M-5.18 -9.06C-7.36 -11.8 -11.86 -7.05 -12.35 -4.48 C-12.74 -2.37 -10.5 -2.65 -8.95 -3.87 Q-6.74 -5.55 -6.55 -7.95 Q-6.2 -9.18 -5.18 -9.06Z",ivory,ink,.61);
            dc.Pop();
            dc.PushTransform(new RotateTransform(6,5.8,-1.45));
            dc.PushTransform(new ScaleTransform(1,1.08,5.8,-1.45));
            Path("M4.52 -1.67C3 -7.4 5.1 -11.92 8.27 -13.03 C10.38 -13.77 10.55 -7.44 7.17 -1.64Z",ivory,ink,.66);
            Path("M5.19 -2.43Q4.65 -8 7.43 -9.26 Q9.45 -8.7 6.37 -2.18Z",aqua);
            dc.Pop();
            dc.Pop();
            Dot(5.8,-1.45,2.1,ivory,ink,.5);
            dc.Pop();
            dc.Pop();
            // Bow and pocket watch
            dc.PushTransform(new TranslateTransform(ProfileBowCenter,31.35));
            Path("M-1.84 .9L-3.12 4.99 -1.69 4.51 -.6 5.34 0 1.6 .6 5.34 1.69 4.51 3.12 4.99 1.84 .9Z",pink,ink,.52);
            Path("M-1.65 -1.3C-6.7 -4.59 -7.49 -3.04 -7.15 .15Q-6.94 4.66 -1.51 1.46L1.51 1.46 Q6.94 4.66 7.15 .15C7.49 -3.04 6.7 -4.59 1.65 -1.3Z",pink,ink,.69);
            Path("M-2 0Q-5.65 -1.02 -6.61 1.47Q-5.88 .31 -2.2 1ZM2 0Q5.65 -1.02 6.61 1.47Q5.88 .31 2.2 1Z",rose);
            Dot(0,0,2.93,gold,ink,.57);
            Dot(0,0,2.22,ivory);
            Stroke("M-.91 -.72L0 0 1.13 -1.29",ink,.52);
            Dot(0,0,.46,gold,ink,.17);
            Dot(0,1.65,.19,gold);
            Dot(-1.66,0,.19,gold);
            Dot(1.66,0,.19,gold);
            Dot(0,-1.66,.19,gold);
            dc.Pop();
        }

        void DianaProfile(bool dark)
        {
            Brush ink=Paint("#59354B");
            Brush brim=Paint("#33303F");
            Brush pink=Paint("#FF587D");
            Brush rose=Paint("#A23B59");
            Brush ivory=Paint("#FFFAF2");
            Brush aqua=Paint("#31B5B8");
            Brush gold=Paint("#F5BB54");
            Brush bronze=Paint("#96542E"),pale=Paint("#F6F0FF"),lilac=Paint("#C6B4D9");
            dc.PushTransform(new TranslateTransform(22,0));
            // Drum shell seated on top of the head
            Path("M-5.7 8.86 Q0 7.3 5.7 8.86 V15.58 C5.68 17.39 -5.68 17.39 -5.7 15.58Z",aqua,ink,.72);
            Path("M-2.24 9.55 H2.24 V16.4 H-2.24Z",pink);
            Stroke("M-5.6 15.48 C-4.65 16.95 4.65 16.95 5.6 15.48",bronze,1.4);
            Stroke("M-5.6 15.48 C-4.65 16.95 4.65 16.95 5.6 15.48",gold,.85);
            dc.DrawEllipse(Paint("#7D4345"),Edge(ink,.69),new Point(0,8.9),5.72,1.32);
            dc.DrawEllipse(null,Edge(gold,.81),new Point(0,8.9),5.64,1.21);
            foreach(int side in new[]{-1,1}){
                foreach(bool inner in new[]{false,true}){
                    double x=side*(inner?2.24:5.52),y=inner?10.08:9.23,z=inner?16.49:15.68;
                    dc.DrawLine(Edge(bronze,1.17),new Point(x,y),new Point(x,z));
                    dc.DrawLine(Edge(gold,.72),new Point(x,y),new Point(x,z));
                    Dot(x,y,.61,gold,bronze,.2);
                    Dot(x,z,.55,gold,bronze,.18);
                }
            }
            Path("M0 11.33 Q.17 13.01 1.37 13.2Q.17 13.32 0 15.05 Q-.17 13.32 -1.37 13.2 Q-.17 13.01 0 11.33Z",ivory);
            // Swept plume
            Path("M-.27 8.53 C-1.02 4.86 1.3 1.35 4.53 1.51 Q5.77 1.53 6.62 2.22 L5.87 2.26 Q8.43 2.89 8.82 5.81 Q7.31 4.12 5.45 4.34 L5.86 4.62 Q4.09 4.34 2.67 5.71 L3.17 5.71 Q1.78 6.48 .34 8.62 Z",pale,Paint("#765275"),.5);
            Path("M.06 8.04 Q1.28 2.04 6.64 3.39 Q2.57 3.22 .06 8.04Z",lilac);
            Dot(0,8.46,.86,gold,bronze,.33);
            dc.Pop();
            // Striped bow and pendant
            dc.PushTransform(new TranslateTransform(ProfileBowCenter,31.18));
            Brush hem=dark?Paint("#BBAABF"):brim;
            Path("M-1.89 .8L-2.86 6.12 -1.37 5.35 -.1 6.32 0 2.23 .39 5.78 1.59 4.85 2.92 5.41 1.99 .8 Z",brim,hem,.35);
            Path("M-1.46 3.1L-1.03 3.87 -1.56 4.6 -2 3.84Z M1.23 2.63L1.75 3.25 1.35 3.9 .85 3.29Z",ivory);
            foreach(int side in new[]{-1,1}){
                dc.PushTransform(new ScaleTransform(side,1));
                var wing=Geometry.Parse("M1.16 -1.45 C3 -3.19 5.84 -4.38 6.65 -2.64 Q7.62 -.96 6.16 .61 Q7.15 1.32 5.02 3.68 Q3.83 5.11 1.35 1.47Z");
                dc.DrawGeometry(ivory,null,wing);
                dc.PushClip(wing);
                Stroke("M1.89 -.99Q5.7 -3.03 7.55 -1.78",brim,1.1);
                Stroke("M1.96 .08 Q5.16 -.83 6.68 .75",brim,1.03);
                Stroke("M1.71 .86Q4.17 1.23 5.78 3.86",brim,1.11);
                dc.Pop();
                dc.DrawGeometry(null,Edge(brim,.57),wing);
                dc.Pop();
            }
            Dot(0,0,2.71,ivory,ink,.53);
            Dot(0,0,2.11,pink,rose,.26);
            Path("M-1.48 -.36 Q-1.36 -1.47 -.27 -1.45 Q-.5 -.64 -1.48 -.36Z",ivory);
            dc.Pop();
        }

        void EileenProfile()
        {
            Brush ink=Paint("#352C49");
            Brush brim=Paint("#33303F");
            Brush pink=Paint("#F36082");
            Brush rose=Paint("#A02850");
            Brush ivory=Paint("#FFFAF2");
            Brush aqua=Paint("#319CB2");
            Brush gold=Paint("#F5BB54");
            Brush navy=Paint("#304265"),blue=Paint("#568AB7"),ice=Paint("#AECDEA"),coral=Paint("#EA365C"),bronze=Paint("#91522B"),butter=Paint("#FFDD83");
            dc.PushTransform(new TranslateTransform(19.54,17.81));
            dc.PushTransform(new RotateTransform(-17.5));
            dc.PushTransform(new ScaleTransform(.99,.99));
            dc.PushTransform(new MatrixTransform(1.043,.029,0,.83,.36,.135));
            // Ruffled edge and oval brim
            Path("M-10 0Q-10.31 1.82 -8.26 1.73 Q-7.69 3 -5.71 2.43 Q-4.8 3.5 -3.05 2.85 Q-1.52 3.87 0 3 Q1.55 3.87 3.05 2.85 Q4.8 3.5 5.71 2.43 Q7.69 3 8.26 1.73 Q10.31 1.82 10 0Z",brim,ink,.45);
            dc.DrawEllipse(aqua,Edge(ink,.6),new Point(0,-.18),9.94,2.45);
            Stroke("M-9.51 -.03C-9.1 2.56 9.1 2.56 9.51 -.03",butter,.43);
            dc.Pop();
            // Carousel
            Path("M-6.81 -7.45H6.81L7.04 -.44C6.55 1.32 -6.55 1.32 -7.04 -.44Z",pink,ink,.67);
            Path("M-6.91 -2.84 Q0 -1.39 6.91 -2.84 L7.04 -.44C6.55 1.32 -6.55 1.32 -7.04 -.44Z",ivory,bronze,.33);
            for(int i=-2;i<=2;i++){
                dc.PushTransform(new TranslateTransform(2.61*i,-.8-.122*i*i));
                Path("M0 -.86L.72 0 0 .86 -.72 0Z",aqua);
                dc.Pop();
            }
            Stroke("M-6.8 -7.09 Q-5.2 -7.9 -2.72 -5.66 Q0 -7.9 2.72 -5.66 Q5.2 -7.9 6.8 -7.09M-2.72 -5.66V-2.42M2.72 -5.66V-2.42",gold,.45);
            // Simplified carousel ponies
            for(int i=-1;i<=1;i++){
                dc.PushTransform(new TranslateTransform(i*4.68,-4.11-.38*i*i));
                double s=i==0?.94:.74;
                dc.PushTransform(new ScaleTransform(s,s));
                Path("M-1.18 -.13Q-1.78 -.96 -2.17 .08Q-1.68 -.22 -1.32 .11 Q-1.37 .49 -1.05 .59 L-1.56 1.33H-1.1L-.45 .64H.4L1.08 1.39 1.43 1.19 .91 .46 1.26 .49 1.67 .94 1.91 .64 1.52 .08 1.04 -.08 1.23 -.78 1.9 -.42 2.07 -.82 1.53 -1.4 1.4 -1.76 Q.51 -1.54 .36 -.35Q-.5 -.16 -1.18 -.13Z",butter);
                dc.Pop();
                dc.Pop();
            }
            // The striped canopy has a pinched top under the star.
            Path("M-7.69 -7.65Q-2.63 -8.62 0 -11.93Q2.63 -8.62 7.69 -7.65 C8.6 -5.52 -8.6 -5.52 -7.69 -7.65Z",pink,ink,.55);
            foreach(int sign in new[]{-1,1}){
                dc.PushTransform(new ScaleTransform(sign,1));
                Path("M0 -11.72Q.82 -8.44 .94 -6.17L3.46 -6.34Q1.59 -8.88 0 -11.72Z M.17 -11.55Q3.66 -8.4 6.85 -7.45L5.54 -6.78Q2.54 -8.37 .17 -11.55Z",ivory);
                dc.Pop();
            }
            Stroke("M-7.59 -7.54C-7.4 -5.61 7.4 -5.61 7.59 -7.54",gold,.6);
            Path("M0 -15.2L.76 -13.92 2.26 -13.54 1.19 -12.43 1.32 -10.98 0 -11.62 -1.32 -10.98 -1.19 -12.43 -2.26 -13.54 -.76 -13.92Z",gold,bronze,.39);
            // Blue and white wing
            Path("M-6.28 -.4Q-11.7 -.52 -12.49 -5.4L-11.15 -4.62Q-13.03 -8.41 -11.95 -12.72Q-10.81 -9.92 -8.82 -8.08L-8.48 -9.44Q-6.28 -6.35 -6.28 -.4Z",ice,navy,.53);
            Path("M-6.75 -1Q-10.32 -2.8 -11.24 -7.8L-9.26 -5.92 -8.86 -7.84Q-6.87 -4.48 -6.75 -1Z",ivory);
            Stroke("M-12.1 -5.13Q-10.22 -2.96 -7.2 -2.33",blue,.47);
            Path("M-6.01 -2.25Q-9 -5.36 -8.43 -1.55Q-8.73 .81 -6.07 -.64 Q-3.38 1.1 -3.76 -1.51 Q-3.44 -4.8 -6.01 -2.25Z",blue,navy,.5);
            Dot(-6.09,-1.47,.63,ice,navy,.31);
            dc.Pop();
            dc.Pop();
            dc.Pop();
            // Two-tier neck bow with a gold hourglass and four-point star.
            dc.PushTransform(new TranslateTransform(ProfileBowCenter,31.46));
            foreach(int sign in new[]{-1,1}){
                dc.PushTransform(new ScaleTransform(sign,1));
                Path("M.84 -.38Q8.91 -2.21 8.37 .27L6.66 3.99Q6.32 4.97 1.05 1.51Z",Paint("#55B9C6"),ink,.63);
                Path("M1.04 -1.34Q8.53 -4.55 7.5 -1.29L6.49 1.6 Q6.4 3.18 1.04 .59Z",coral,ink,.71);
                Path("M1.27 -.36Q3.69 -1.39 4.48 -.88Q3.34 -.73 1.12 .27Z",rose);
                dc.Pop();
            }
            Path("M-2.16 -2.43H2.16L1.01 .09 2.62 3.51H-2.62L-1.01 .09Z",gold,ink,.53);
            Path("M0 -1.79L.53 -.34 1.77 .12 .53 .6 0 2.11 -.53 .6 -1.77 .12 -.53 -.34Z",ivory,bronze,.21);
            dc.Pop();
        }
    }
}
