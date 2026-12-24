using System.Text;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;

namespace ImageToImageConverter.Core.Tests;

public class RawMetadataTests
{
    [Theory]
    [InlineData("foto.dng")]
    [InlineData("foto.nef")]
    public async Task Raw_DateAndCamera_AreReadAndKept(string name)
    {
        using var t = new TestFolder();
        WriteDng(t.PathOf(name));
        var taken = new DateTime(2017, 1, 12, 9, 31, 42);
        const string camera = "Acme Modello 7";

        var item = ImageInspector.Inspect(t.PathOf(name), t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(taken, item.DateTaken);
        Assert.Equal(camera, item.CameraModel);

        var options = new ConversionOptions { TargetFormatId = "jpeg", DestinationMode = DestinationMode.OutputFolder, OutputFolder = t.PathOf("out") };
        var summary = await ConversionEngine.ConvertAsync([item], options, cancellationToken: TestContext.Current.CancellationToken);
        var output = ImageInspector.Inspect(summary.Outcomes[0].OutputPath!, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(taken, output.DateTaken);
        Assert.Equal(camera, output.CameraModel);
    }

    /// <summary>DNG minimo (mosaico a 16 bit non compresso) con marca, modello e data.</summary>
    private static void WriteDng(string path)
    {
        const int width = 64, height = 48;
        static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s + "\0");
        static byte[] Short(params int[] v) => v.SelectMany(x => BitConverter.GetBytes((ushort)x)).ToArray();
        static byte[] Long(params int[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        static byte[] Fraction(params int[] v) => Long(v.SelectMany(x => new[] { x, 1 }).ToArray());

        // Tipi TIFF: 1 byte, 2 testo, 3 short, 4 long, 5 razionale, 10 razionale con segno.
        var tags = new List<(int Tag, int Type, int Count, byte[] Data)>
        {
            (254, 4, 1, Long(0)),
            (256, 4, 1, Long(width)),
            (257, 4, 1, Long(height)),
            (258, 3, 1, Short(16)),
            (259, 3, 1, Short(1)),
            (262, 3, 1, Short(32803)),
            (271, 2, 5, Ascii("Acme")),
            (272, 2, 10, Ascii("Modello 7")),
            (273, 4, 1, Long(0)),
            (274, 3, 1, Short(1)),
            (277, 3, 1, Short(1)),
            (278, 4, 1, Long(height)),
            (279, 4, 1, Long(width * height * 2)),
            (306, 2, 20, Ascii("2017:01:12 09:31:42")),
            (33421, 3, 2, Short(2, 2)),
            (33422, 1, 4, [0, 1, 1, 2]),
            (50706, 1, 4, [1, 4, 0, 0]),
            (50708, 2, 14, Ascii("Acme Sensore7")),
            (50721, 10, 9, Fraction(1, 0, 0, 0, 1, 0, 0, 0, 1)),
            (50728, 5, 3, Fraction(1, 1, 1)),
        };

        // Intestazione, IFD, poi i valori più lunghi di 4 byte e infine i pixel.
        int extraStart = 8 + 2 + tags.Count * 12 + 4;
        int pixelStart = extraStart + tags.Sum(e => e.Data.Length > 4 ? e.Data.Length + e.Data.Length % 2 : 0);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8);
        writer.Write((ushort)tags.Count);
        var extra = new MemoryStream();
        foreach (var (tag, type, count, data) in tags)
        {
            writer.Write((ushort)tag);
            writer.Write((ushort)type);
            writer.Write(count);
            if (tag == 273)
            {
                writer.Write(pixelStart);
            }
            else if (data.Length <= 4)
            {
                writer.Write(data);
                writer.Write(new byte[4 - data.Length]);
            }
            else
            {
                writer.Write(extraStart + (int)extra.Length);
                extra.Write(data);
                extra.Write(new byte[data.Length % 2]);
            }
        }
        writer.Write(0);
        writer.Write(extra.ToArray());
        for (int i = 0; i < width * height; i++)
        {
            writer.Write((ushort)20000);
        }
    }
}
