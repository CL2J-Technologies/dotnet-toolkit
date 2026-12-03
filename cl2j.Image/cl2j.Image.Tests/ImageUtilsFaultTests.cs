using Xunit;

namespace cl2j.Image.Tests
{
    /// <summary>
    ///     <c>ImageUtils.ReadImage</c> turns every exception into a <c>null</c> image and a reason,
    ///     because a caller handling an upload must never see the decoder fail. These tests make
    ///     the decoder throw rather than return an error code, to check that reason.
    ///
    ///     <para>
    ///     The trigger is a file whose header is valid and declares a bitmap too large to allocate:
    ///     SkiaSharp reads the header, then throws "Unable to allocate pixels for the bitmap" when
    ///     the library asks for the buffer. Skia sizes a bitmap in 32 bits, so 30,000 x 30,000
    ///     pixels at four bytes each fails on every platform without allocating anything, and the
    ///     input is 54 bytes.
    ///     </para>
    /// </summary>
    public sealed class ImageUtilsFaultTests
    {
        private const int Oversized = 30_000;

        /// <summary>A 32-bit BMP header declaring <see cref="Oversized"/> squared pixels, and no pixels.</summary>
        private static byte[] OversizedBmp(string? signatureAt4 = null)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write((byte)'B'); w.Write((byte)'M'); w.Write(54); w.Write(0); w.Write(54);
            w.Write(40); w.Write(Oversized); w.Write(Oversized); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            w.Flush();
            var bytes = ms.ToArray();

            // The BMP reader ignores the file size and the reserved fields, which are bytes 2 to 9:
            // the first twelve bytes can therefore also read as the "ftyp" box of a HEIC file.
            if (signatureAt4 != null)
            {
                "ftyp"u8.CopyTo(bytes.AsSpan(4));
                System.Text.Encoding.ASCII.GetBytes(signatureAt4).CopyTo(bytes.AsSpan(8));
            }

            return bytes;
        }

        [Fact]
        public void The_oversized_header_is_a_valid_image_to_the_header_read_so_the_failure_comes_from_the_decode()
        {
            var header = ImageUtils.Identify(OversizedBmp());

            Assert.NotNull(header);
            Assert.Equal(Oversized, header.Width);
            Assert.Equal(Oversized, header.Height);
            Assert.Equal("BMP", header.Format);
        }

        [Fact]
        public void Identify_returns_null_when_the_header_read_throws()
        {
            // No input makes SKCodec throw, so the read is replaced. The bytes are those of a file
            // the real read accepts: the null comes from the exception and from nothing else.
            var bytes = OversizedBmp();

            var header = ImageUtils.Identify(bytes, _ => throw new InvalidOperationException("from the native side"));

            Assert.Null(header);
        }

        [Fact]
        public void ReadImage_returns_null_and_names_the_exception_when_the_bitmap_cannot_be_allocated()
        {
            var image = ImageUtils.ReadImage(OversizedBmp(), out var failure);

            Assert.Null(image);
            Assert.NotNull(failure);
            Assert.StartsWith("Exception: ", failure);
            Assert.DoesNotContain("does not read", failure);
        }

        [Fact]
        public void ReadImage_without_the_failure_parameter_returns_null_for_the_same_file()
        {
            Assert.Null(ImageUtils.ReadImage(OversizedBmp()));
        }

        [Fact]
        public void ReadImage_names_the_unsupported_format_when_the_decode_throws_on_a_file_that_says_it_is_one()
        {
            var bytes = OversizedBmp("heic");
            Assert.Equal("HEIC", ImageUtils.NameUnsupportedFormat(bytes));

            var image = ImageUtils.ReadImage(bytes, out var failure);

            Assert.Null(image);
            Assert.Equal("HEIC, which this decoder does not read (Exception)", failure);
        }
    }
}
