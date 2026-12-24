using System.Windows;
using System.Windows.Media;

namespace CuttingOptimizer.Desktop;

public partial class MainWindow
{
    private const string Petal = "M0,0 C-5,-3 -10,-15 -3,-19 L0,-16 L3,-19 C11,-15 6,-4 0,0Z";
    private const string Curled = "M0,0 Q-7,-10 1,-19 L2,-16 L5,-17 Q6,-9 0,0Z";

    private static DrawingImage DrawPetals(Palette theme, bool right)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            var bounds = new RectangleGeometry(new Rect(0,0,470,62));
            dc.DrawGeometry(Brushes.Transparent,null,bounds);
            dc.PushClip(bounds);
            var rose = Paint(theme.Primary);
            void Fall(double x, double y, double scale, double tilt, double alpha, bool curled = false)
            {
                dc.PushTransform(new TranslateTransform(right ? x + 90 : x,y));
                dc.PushTransform(new RotateTransform(tilt));
                dc.PushTransform(new ScaleTransform(scale,scale));
                dc.PushOpacity(Math.Abs(alpha));
                dc.DrawGeometry(alpha < 0 ? rose : Brushes.White,null,Geometry.Parse(curled ? Curled : Petal));
                dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
            }

            // 保留顶栏中部和文字所在的水平区域，部分花瓣越过边缘形成飘落感。
            if (!right)
            {
                Fall(3,4,.56,109,-.24,true);
                Fall(41,12,.64,38,.65,true);
                Fall(73,3,.56,104,-.36);
                Fall(12,51,.47,43,.81);
                Fall(29,61,.55,78,.69,true);
                Fall(68,59,.6,103,-.35,true);
                Fall(119,51,.68,125,.65);
                Fall(139,10,.71,52,-.26,true);
                Fall(184,4,.71,115,.76);
                Fall(193,58,.54,94,-.29);
                Fall(261,54,.57,118,.6,true);
                Fall(281,14,.79,42,-.24);
                Fall(350,54,.61,62,.6,true);
                Fall(392,28,.55,43,.54);
                Fall(439,50,.42,-32,-.22,true);
                Fall(-4,19,1.28,42,.82);
                Fall(23,2,.82,111,-.33,true);
                Fall(58,13,.75,49,.71);
                Fall(101,6,.51,78,.52,true);
                Fall(15,34,.66,-42,.64,true);
                Fall(2,65,1.1,33,-.38);
                Fall(47,49,.92,127,.83);
                Fall(89,57,.57,66,-.28,true);
                Fall(146,64,.76,48,.66);
                Fall(235,7,.55,99,.68,true);
                Fall(292,62,.66,74,.59,true);
                Fall(306,43,.94,36,.84);
                Fall(337,26,.65,-40,-.34,true);
                Fall(352,9,.78,66,.59);
            }
            else
            {
                Fall(-72,24,.43,49,.48,true);
                Fall(-29,51,.53,71,-.21);
                Fall(12,10,.62,70,.62);
                Fall(86,5,.5,106,.69,true);
                Fall(145,53,.49,120,.72);
                Fall(175,8,.64,63,.57,true);
                Fall(222,63,.57,54,.78);
                Fall(238,5,.64,104,-.4,true);
                Fall(284,60,.77,68,.69);
                Fall(299,4,.56,105,.84);
                Fall(332,49,.65,131,.87,true);
                Fall(368,43,.52,-43,.78);
                Fall(62,56,.65,64,.52,true);
                Fall(109,66,.89,54,.76);
                Fall(137,7,.69,70,-.31,true);
                Fall(186,54,.7,113,-.29,true);
                Fall(206,11,.79,52,.81);
                Fall(256,51,.86,126,.65);
                Fall(275,9,.65,72,.68,true);
                Fall(314,56,.6,97,-.34,true);
                Fall(329,12,.91,41,.83);
                Fall(347,3,.64,108,-.4,true);
                Fall(364,16,1.28,39,.86);
                Fall(375,36,.74,-28,-.37,true);
                Fall(351,57,.64,84,.79);
                Fall(365,65,1.02,52,.78);
            }
            dc.Pop();
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    private static DrawingImage DrawOrnament(Palette theme, bool button)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            // 固定画布边界，按钮中间留给文字。
            dc.DrawRectangle(Brushes.Transparent, null, button ? new Rect(0,0,124,40) : new Rect(0,0,360,60));
            var white = Brushes.White;
            var color = button ? white : Paint(theme.Primary);
            const string star = "M0,-10 Q1,-1 8,0 Q1,1 0,10 Q-1,1 -8,0 Q-1,-1 0,-10Z";
            const string leaf = "M-14,6 Q-13,-10 15,-9 Q11,10 -14,6 L7,-5Z";
            const string cloud = "M-22,7 C-30,6 -29,-6 -19,-6 C-16,-20 3,-20 7,-8 C17,-12 21,-5 20,-2 C30,-2 30,7 22,7Z";

            void Stamp(string shape, Brush fill, double x, double y, double size, double angle = 0, double opacity = 1)
            {
                dc.PushTransform(new TranslateTransform(x,y));
                dc.PushTransform(new RotateTransform(angle));
                dc.PushTransform(new ScaleTransform(size,size));
                dc.PushOpacity(opacity);
                dc.DrawGeometry(fill,null,Geometry.Parse(shape));
                dc.Pop(); dc.Pop(); dc.Pop(); dc.Pop();
            }

            if (button)
            {
                switch (theme.Id)
                {
                    case "pink":
                        Stamp(Petal,white,3,19,.67,33);
                        Stamp(Petal,white,17,22,.39,68,.8);
                        Stamp(Petal,white,11,37,.42,-36,.68);
                        Stamp(Petal,white,107,34,.57,65);
                        Stamp(Petal,white,119,21,.4,-28,.78);
                        break;
                    case "mint": Stamp(leaf,white,13,26,.61,-17); Stamp(leaf,white,111,12,.52,165); break;
                    case "blue": Stamp(cloud,white,14,29,.43); Stamp(cloud,white,112,13,.32); break;
                    default: Stamp(star,white,13,25,.9); Stamp(star,white,110,13,.78); Stamp(star,white,118,21,.36); break;
                }
            }
            else switch (theme.Id)
            {
                case "pink":
                    // 粉色的装饰固定在两边，中央保持空白。
                    break;
                case "mint":
                    Stamp("M19,42 Q80,44 123,21 Q88,45 19,42Z M237,42 Q286,39 333,16 Q300,38 237,42Z",color,0,0,1,0,.52);
                    foreach (int x in new[] { 44, 251 })
                    {
                        Stamp(leaf,color,x+10,29,.96,70,.56);
                        Stamp(leaf,white,x+31,43,1,42);
                        Stamp(leaf,color,x+40,21,.87,84,.76);
                        Stamp(leaf,white,x+63,22,.8,-3);
                    }
                    Stamp(leaf,color,171,32,.86,-18,.42);
                    Stamp(leaf,white,197,22,.65,60);
                    break;
                case "violet":
                    Stamp("M5,-21 A22,22 0 1 0 21,8 A19,19 0 0 1 5,-21Z",white,172,30,1);
                    Stamp(star,color,185,21,.9,8,.68);
                    foreach (int x in new[] { 42, 213 })
                    {
                        Stamp(star,white,x,33,.76); Stamp(star,color,x+31,18,.53,0,.55);
                        Stamp(star,color,x+57,36,1.15,0,.48);
                        Stamp(star,white,x+85,22,1.25,10); Stamp(star,white,x+97,39,.5);
                    }
                    break;
                default:
                    Stamp(cloud,white,48,35,1.05); Stamp(cloud,white,103,18,.57,0,.76);
                    Stamp(cloud,white,298,41,.91);
                    var pen = new Pen(color,1.6) { DashStyle = DashStyles.Dash };
                    dc.PushOpacity(.48);
                    dc.DrawGeometry(null,pen,Geometry.Parse("M96,43 C130,56 182,22 158,20 C137,18 161,60 207,32"));
                    dc.Pop();
                    Stamp("M-23,-6 L24,-14 L-6,4Z M-5,6 L24,-14 L5,19Z",color,235,24,1,-6,.72);
                    Stamp("M-5,6 L-5,16 L1,12Z",white,235,24,1,-6);
                    break;
            }
        }
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
