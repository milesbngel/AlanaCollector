using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Alana;

internal sealed class WhaleAnimation
{
    private const int Grid = 4;
    private const int OpenFrame = 7;
    private static readonly Lazy<CroppedBitmap[]> SpriteFrames = new(LoadFrames);
    private readonly Image image;
    private readonly CroppedBitmap[] frames;
    private readonly DispatcherTimer timer;
    private int index;
    private bool hovering;
    private bool swallowing;

    public WhaleAnimation(Image image)
    {
        this.image = image;
        frames = SpriteFrames.Value;
        image.Source = frames[0];
        timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        timer.Tick += Tick;
    }

    internal static BitmapSource IdleFrame => SpriteFrames.Value[0];

    private static CroppedBitmap[] LoadFrames()
    {
        var sheet = new BitmapImage(new Uri("pack://application:,,,/Alana;component/Assets/whale-frames.png"));
        int width = sheet.PixelWidth / Grid;
        int height = sheet.PixelHeight / Grid;
        var frames = new CroppedBitmap[Grid * Grid];
        for (int frame = 0; frame < frames.Length; frame++)
        {
            var bitmap = new CroppedBitmap(sheet, new Int32Rect(
                frame % Grid * width, frame / Grid * height, width, height));
            bitmap.Freeze();
            frames[frame] = bitmap;
        }
        return frames;
    }

    public void Hover(bool value)
    {
        if (hovering == value)
            return;
        hovering = value;
        timer.Start();
    }

    public void Swallow()
    {
        hovering = false;
        swallowing = true;
        if (index > OpenFrame)
            SetFrame(0);
        timer.Start();
    }

    public void Stop() => timer.Stop();

    private void Tick(object? sender, EventArgs e)
    {
        if (swallowing)
        {
            if (index < frames.Length - 1)
            {
                SetFrame(index + 1);
                return;
            }
            swallowing = false;
            SetFrame(0);
        }

        int target = hovering ? OpenFrame : 0;
        if (index != target)
            SetFrame(index + Math.Sign(target - index));
        if (index == target)
            timer.Stop();
    }

    private void SetFrame(int frame)
    {
        index = frame;
        image.Source = frames[index];
    }
}
