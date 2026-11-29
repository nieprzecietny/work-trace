using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using WinForms = System.Windows.Forms;

namespace WorkTrace.App.Tests.Tray;

/// <summary>Runs window code on an STA thread and draws a window into a bitmap without ever showing it.</summary>
internal static class TrayRender
{
    public static string Directory { get; } = Path.Combine(RepositoryRoot(), ".artifacts", "tray");

    public static void OnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    /// <summary>The window's client area with its child controls, as it would be painted.</summary>
    public static Bitmap Draw(WinForms.Form form)
    {
        _ = form.Handle;
        var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.ClientSize));
        foreach (WinForms.Control child in form.Controls)
        {
            _ = child.Handle;
            child.DrawToBitmap(bitmap, child.Bounds);
        }

        return bitmap;
    }

    public static string Save(Bitmap bitmap, string name)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = Path.Combine(Directory, name + ".png");
        bitmap.Save(path, ImageFormat.Png);
        return path;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WorkTrace.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("WorkTrace.sln was not found above the test output directory.");
    }
}
