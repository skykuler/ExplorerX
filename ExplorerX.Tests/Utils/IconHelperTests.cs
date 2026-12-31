using System;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExplorerX.Tests.Infrastructure;
using ExplorerX.Utils;
using Xunit;

namespace ExplorerX.Tests.Utils;

/// <summary>
/// <c>IconHelper.NormalizeIconBounds</c>（private static）的边界测试：
/// 构造可控 alpha 的 256x256 位图，验证"内容铺满/内容偏小/全透明/无 alpha 格式"四类分支。
/// </summary>
public class IconHelperNormalizeBoundsTests
{
    private const int Size = 256;

    private static readonly MethodInfo Method = typeof(IconHelper).GetMethod(
        "NormalizeIconBounds",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("找不到 IconHelper.NormalizeIconBounds");

    private static BitmapSource Call(BitmapSource source) => (BitmapSource)Method.Invoke(null, new object[] { source })!;

    /// <summary>生成 256x256 位图，rect 区域 alpha=255，其余全透明。</summary>
    private static BitmapSource MakeIcon(int left, int top, int width, int height,
        PixelFormat? format = null, byte alpha = 255)
    {
        var stride = Size * 4;
        var pixels = new byte[stride * Size];
        for (var y = top; y < top + height; y++)
        {
            for (var x = left; x < left + width; x++)
            {
                if (x < 0 || x >= Size || y < 0 || y >= Size)
                {
                    continue;
                }
                pixels[y * stride + x * 4 + 0] = 0x40;   // B
                pixels[y * stride + x * 4 + 1] = 0x80;   // G
                pixels[y * stride + x * 4 + 2] = 0xC0;   // R
                pixels[y * stride + x * 4 + 3] = alpha;  // A
            }
        }

        var bitmap = BitmapSource.Create(Size, Size, 96, 96, format ?? PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    [Fact]
    public void 环境就绪()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(0, 0, Size, Size);
        Assert.Equal(Size, icon.PixelWidth);
    }

    [Fact]
    public void 内容铺满_原样返回()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(0, 0, Size, Size);
        Assert.Same(icon, Call(icon));
    }

    [Fact]
    public void 内容略小于阈值上限_原样返回()
    {
        WpfTestHost.EnsureInitialized();
        // 103 / 256 = 40.2% > 40% 阈值，不裁剪
        var icon = MakeIcon(70, 70, 103, 103);
        Assert.Same(icon, Call(icon));
    }

    [Fact]
    public void 内容刚好低于阈值_裁剪并放大回画布()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(78, 78, 100, 100);
        var result = Call(icon);
        Assert.NotSame(icon, result);
        Assert.Equal(Size, result.PixelWidth);
        Assert.Equal(Size, result.PixelHeight);

        var transformed = Assert.IsType<TransformedBitmap>(result);
        var cropped = Assert.IsType<CroppedBitmap>(transformed.Source);
        Assert.Equal(new System.Windows.Int32Rect(78, 78, 100, 100), cropped.SourceRect);
    }

    [Fact]
    public void 左上角小图标_裁剪到内容区域()
    {
        WpfTestHost.EnsureInitialized();
        // 7-Zip 场景：256 画布上内容只有 32x32，贴在左上角
        var icon = MakeIcon(0, 0, 32, 32);
        var result = Call(icon);

        var transformed = Assert.IsType<TransformedBitmap>(result);
        var cropped = Assert.IsType<CroppedBitmap>(transformed.Source);
        Assert.Equal(new System.Windows.Int32Rect(0, 0, 32, 32), cropped.SourceRect);
        Assert.Equal(Size, result.PixelWidth);
        Assert.Equal(Size, result.PixelHeight);
    }

    [Fact]
    public void 居中内容_按长边等比放大()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(64, 64, 64, 64);
        var transformed = Assert.IsType<TransformedBitmap>(Call(icon));
        Assert.Equal(Size, transformed.PixelWidth);
        Assert.Equal(Size, transformed.PixelHeight);
    }

    [Fact]
    public void 细高内容_放大后高度撑满宽度按比例()
    {
        WpfTestHost.EnsureInitialized();
        // 40x200：宽 15.6% < 40% -> 裁剪；scale = min(256/40, 256/200) = 1.28
        var icon = MakeIcon(100, 20, 40, 200);
        var transformed = Assert.IsType<TransformedBitmap>(Call(icon));
        Assert.Equal(Size, transformed.PixelHeight);
        Assert.InRange(transformed.PixelWidth, 45, 55);
    }

    [Fact]
    public void 全透明_原样返回()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(0, 0, 0, 0);
        Assert.Same(icon, Call(icon));
    }

    [Fact]
    public void alpha阈值_8被视为透明_9被视为内容()
    {
        WpfTestHost.EnsureInitialized();
        var transparent = MakeIcon(0, 0, 1, 1, alpha: 8);
        Assert.Same(transparent, Call(transparent));   // alpha<=8：判定为无内容

        var opaque = MakeIcon(0, 0, 1, 1, alpha: 9);
        var result = Call(opaque);
        Assert.NotSame(opaque, result);
        Assert.Equal(Size, result.PixelWidth);
    }

    [Fact]
    public void 无alpha格式_原样返回()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(0, 0, 32, 32, PixelFormats.Bgr32);
        Assert.Same(icon, Call(icon));
    }

    [Fact]
    public void Pbgra32格式_同样参与规整()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(0, 0, 32, 32, PixelFormats.Pbgra32);
        var result = Call(icon);
        Assert.NotSame(icon, result);
        Assert.Equal(Size, result.PixelWidth);
    }

    [Fact]
    public void 结果已冻结_可跨线程读取()
    {
        WpfTestHost.EnsureInitialized();
        var icon = MakeIcon(0, 0, 32, 32);
        var result = Call(icon);
        Assert.True(result.IsFrozen);
    }

    [Fact]
    public void 非正方形画布按较小缩放比放大()
    {
        WpfTestHost.EnsureInitialized();
        var stride = 64 * 4;
        var pixels = new byte[stride * 128];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                pixels[y * stride + x * 4 + 3] = 255;
            }
        }
        var icon = BitmapSource.Create(64, 128, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        icon.Freeze();

        var result = Call(icon);
        var transformed = Assert.IsType<TransformedBitmap>(result);
        // 8x8 -> scale = min(64/8, 128/8) = 8 -> 64x64（不放大到 128）
        Assert.Equal(64, transformed.PixelWidth);
        Assert.Equal(64, transformed.PixelHeight);
    }
}
