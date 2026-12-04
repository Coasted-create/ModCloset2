using System.Numerics;
using ModCloset2.Fit;
using ModCloset2.Photo;
using Xunit;

namespace ModCloset2.Tests;

public class HeatViewTests
{
    private static FitMesh Mesh((Vector3[] P, int[] T) s)
        => FitMesh.Of(s.P, s.T);

    private static (int Red, int Cloth) Count(byte[] rgba)
    {
        int red = 0, cloth = 0;
        for (var i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i] > 200 && rgba[i + 1] < 120 && rgba[i + 2] < 120)
                ++red;
            else if (rgba[i + 2] > rgba[i] && rgba[i + 2] > 120)
                ++cloth;
        }

        return (red, cloth);
    }

    [Fact]
    public void ClothThatFitsIsNotRed()
    {
        var body  = Mesh(Shapes.Tube(0.14f, 0.9f, 1.4f));
        var piece = Mesh(Shapes.Tube(0.15f, 1.0f, 1.3f));
        var (red, cloth) = Count(HeatView.Render(piece, body, 0, 160, 200));
        Assert.Equal(0, red);
        Assert.True(cloth > 2000);
    }

    [Fact]
    public void ClothInsideTheBodyIsRedFromEverySide()
    {
        // the piece goes in by 2 cm: it is hidden under the body, so only where it is in front shows; here it sticks out
        // at the top and bottom of a body that bulges in the middle
        var body  = Mesh(Shapes.Tube(0.14f, 1.1f, 1.2f));
        var piece = Mesh(Shapes.Tube(0.12f, 1.0f, 1.3f));
        var heat  = HeatView.Heat(piece, body);
        Assert.Contains(heat, h => h > 0.01f);
        foreach (var yaw in new[] { 0f, 90f, 180f })
        {
            var (red, _) = Count(HeatView.Render(piece, body, yaw, 160, 200));
            Assert.True(red > 50, $"turned {yaw}: {red} red pixels");
        }
    }

    [Fact]
    public void MakesAPng()
    {
        var body  = Mesh(Shapes.Tube(0.14f, 0.9f, 1.4f));
        var piece = Mesh(Shapes.Tube(0.15f, 1.0f, 1.3f));
        var png   = PngWriter.Encode(HeatView.Render(piece, body, 45, 64, 80), 64, 80);
        Assert.Equal((64, 80), PngWriter.Decode(png) is { } d ? (d.Width, d.Height) : (0, 0));
    }
}
