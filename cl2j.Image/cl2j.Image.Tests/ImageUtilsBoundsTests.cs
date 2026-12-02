using SkiaSharp;
using Xunit;

namespace cl2j.Image.Tests
{
    /// <summary>
    ///     The bounds <c>ImageUtils.Crop</c> computes and the orientations <c>ExifUtils</c> is
    ///     handed: what keeps both inside the image.
    /// </summary>
    public sealed class ImageUtilsBoundsTests
    {
        private const int Width = 4;
        private const int Height = 3;

        [Fact]
        public void Crop_keeps_the_box_around_the_dark_pixels_of_every_black_and_white_pattern()
        {
            //All 4,096 patterns of a 4 x 3 image: bit n of the pattern darkens pixel n. This is what
            //lets Crop hand its bounds to the extraction without checking them again.
            for (var pattern = 0; pattern < 1 << (Width * Height); ++pattern)
            {
                var bits = pattern;
                using var source = TestImages.Grey(Width, Height, (x, y) => Dark(bits, x, y) ? (byte)(10 * (y * Width + x)) : (byte)255);

                var dark = (from y in Enumerable.Range(0, Height)
                            from x in Enumerable.Range(0, Width)
                            where Dark(bits, x, y)
                            select (X: x, Y: y)).ToList();
                var left = dark.Count == 0 ? 0 : dark.Min(p => p.X);
                var top = dark.Count == 0 ? 0 : dark.Min(p => p.Y);
                var width = dark.Count == 0 ? Width : dark.Max(p => p.X) - left + 1;
                var height = dark.Count == 0 ? Height : dark.Max(p => p.Y) - top + 1;

                var cropped = ImageUtils.Crop(source);
                try
                {
                    Assert.True(width == cropped.Width && height == cropped.Height,
                        $"Pattern {pattern}: expected {width} x {height}, got {cropped.Width} x {cropped.Height}.");
                    Assert.Equal(width == Width && height == Height, ReferenceEquals(source, cropped));
                    Assert.Equal(source.GetPixel(left, top), cropped.GetPixel(0, 0));
                    Assert.Equal(source.GetPixel(left + width - 1, top + height - 1), cropped.GetPixel(width - 1, height - 1));
                }
                finally
                {
                    if (!ReferenceEquals(source, cropped))
                        cropped.Dispose();
                }
            }

            static bool Dark(int pattern, int x, int y) => (pattern & (1 << (y * Width + x))) != 0;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(9)]
        [InlineData(255)]
        public void An_orientation_tag_outside_the_EXIF_range_is_read_as_upright(int orientation)
        {
            var bytes = TestImages.WithExif(TestImages.Jpeg(6, 4), orientation);

            using var image = ImageUtils.ReadImage(bytes);

            Assert.NotNull(image);
            Assert.Equal(SKEncodedOrigin.TopLeft, image.Origin);
            Assert.False(ExifUtils.RotateFlipIfRequired(image));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(9)]
        public void An_orientation_the_library_does_not_know_leaves_the_pixels_where_they_are(int orientation)
        {
            //Only reachable from inside the library: see the test above for what a file can give.
            using var image = TestImages.Grey(3, 2, (x, y) => (byte)(10 * (y * 3 + x)));
            image.Origin = (SKEncodedOrigin)orientation;

            ExifUtils.RotateFlipIfRequired(image);

            Assert.Equal(SKEncodedOrigin.TopLeft, image.Origin);
            Assert.Equal(3, image.Width);
            Assert.Equal(2, image.Height);
            for (var y = 0; y < 2; ++y)
            {
                for (var x = 0; x < 3; ++x)
                    Assert.Equal(10 * (y * 3 + x), image.GetPixel(x, y).R);
            }
        }
    }
}
