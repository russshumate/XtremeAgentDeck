using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;

namespace XtremeAgentDeck.Controls;

/// <summary>Shows text as a QR code: black on white with a quiet zone, whatever the theme, so any camera can read it.</summary>
public sealed partial class QrCodeView : ContentControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(QrCodeView), new PropertyMetadata("", (d, _) => ((QrCodeView)d).Render()));

    private readonly Image _image = new() { Stretch = Stretch.Uniform };

    public QrCodeView()
    {
        Content = _image;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private void Render()
    {
        if (string.IsNullOrEmpty(Text))
        {
            _image.Source = null;
            return;
        }

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(Text, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix; // Includes the quiet zone.
        const int Scale = 8;
        var size = matrix.Count * Scale;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            var row = matrix[y / Scale];
            for (var x = 0; x < size; x++)
            {
                var value = row[x / Scale] ? (byte)0 : (byte)255;
                var at = (y * size + x) * 4;
                pixels[at] = value;     // B
                pixels[at + 1] = value; // G
                pixels[at + 2] = value; // R
                pixels[at + 3] = 255;   // A
            }
        }

        var bitmap = new WriteableBitmap(size, size);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(pixels, 0, pixels.Length);
        }

        bitmap.Invalidate();
        _image.Source = bitmap;
    }
}
