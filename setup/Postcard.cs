using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shape = System.Windows.Shapes.Path;

namespace LetterSetup
{
    internal static class Art
    {
        public static T Element<T>(string name)
        {
            using var stream = Bundle.Read(name);
            return (T)XamlReader.Load(stream);
        }

        public static BitmapFrame Icon()
        {
            using var bytes = Bundle.Read("Letter.ico");
            var images = BitmapDecoder.Create(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapFrame best = images.Frames[0];
            foreach (var frame in images.Frames) if (frame.PixelWidth > best.PixelWidth) best = frame;
            return best;
        }

        public static Canvas Scene()
        {
            Canvas scene = Element<Canvas>("Postcard.xaml");
            var random = new Random(404);
            var far = (Canvas)scene.FindName("FarTrees");
            var near = (Canvas)scene.FindName("NearTrees");
            var pines = (Canvas)scene.FindName("Pines");
            var silhouette = Geometry.Parse("M0 0 L-4 17 -2.5 16 -7 30 -4.4 28 -10 43 -6.5 41 -12.9 56 -7.7 53 -16 70 -9 67 -19 86 -11 84 -20 93 -2 89 -1 100 1 100 2 89 19 93 10 83 18 86 10 67 16 70 8 54 13 57 6 40 10 44 4.5 28 7.5 30 2.5 16 4.5 18 Z");
            silhouette.Freeze();
            void Tree(Canvas layer, double x, double y, double height, string hex, double width = 1)
            {
                var brush = (Brush)new BrushConverter().ConvertFromString(hex);
                brush.Freeze();
                var pine = new Shape {
                    Data = silhouette, Fill = brush,
                    RenderTransform = new ScaleTransform(height / 100 * width, height / 100)
                };
                Canvas.SetLeft(pine, x);
                Canvas.SetTop(pine, y - height);
                layer.Children.Add(pine);
            }
            for (double x = 0; x < 297; x += 2.4 + random.NextDouble() * 3.4)
            {
                double y = x < 120 ? 346 - (120 - x) * .11 : 343 - (x - 120) * .28;
                Tree(far, x, y, 12 + random.NextDouble() * 29, "#628871", .9);
            }
            for (double x = 0; x < 89; x += 4 + random.NextDouble() * 4)
            {
                Tree(near, x, 370 + x * .26, 18 + random.NextDouble() * (65 - x * .5), "#315E4A");
                Tree(near, 287 - x, 340 + x * .41, 15 + random.NextDouble() * (69 - x * .6), "#36654E");
            }
            for (double x = 1; x < 114; x += 7 + random.NextDouble() * 5)
            {
                Tree(pines, x * .85, 405 + x * .20, 19 + random.NextDouble() * (74 - x * .6), "#204D3B");
                Tree(pines, 286 - x, 379 + x * .52, 18 + random.NextDouble() * (82 - x * .62), "#204D3B");
            }
            foreach (double[] a in new[] {
                    new double[] { 0,458,163 }, new double[] { 24,462,119 }, new double[] { 47,475,100 },
                    new double[] { 71,488,64 }, new double[] { 275,464,185 }, new double[] { 250,451,132 },
                    new double[] { 227,482,121 }, new double[] { 210,476,77 }, new double[] { 181,484,61 },
                    new double[] { 161,491,37 }
                }) Tree(pines, a[0], a[1], a[2], "#193F33", .94);

            const int w = 568, h = 992;
            var pixels = new byte[w * h];
            random.NextBytes(pixels);
            var bitmap = BitmapSource.Create(w, h, 192, 192, PixelFormats.Gray8, null, pixels, w);
            bitmap.Freeze();
            ((Image)scene.FindName("Grain")).Source = bitmap;
            return scene;
        }
    }
}
