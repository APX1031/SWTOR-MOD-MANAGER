#if !PUBLIC_BUILD
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ModManager;

// --shots <dir> --root <sandbox>: renders the main window once per theme to PNGs (DEVKIT build only).
// Runs the UI on a worker thread with patching, drag-drop and FAST SWAP switched off.
static class Shots
{
	public static void Run(string dir)
	{
		Directory.CreateDirectory(dir);
		var worker = new Thread(() =>
		{
			foreach (var theme in Skin.All)
			{
				try
				{
					Skin.Init(theme.Id);
					MainForm.ShotModeAll = true;
					using var f = new MainForm(Array.Empty<string>());
					f.StartPosition = FormStartPosition.Manual;
					f.Location = new Point(0, 0);
					f.Size = new Size(1500, 900);
					f.ShowInTaskbar = false;
					f.Opacity = 0.01;   // invisible on screen, still rendered
					f.Show();
					Pump(2500);
					f.PrepareShot();
					Pump(800);
					using var bmp = new Bitmap(f.Width, f.Height);
					f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
					bmp.Save(Path.Combine(dir, "theme_" + theme.Id + ".png"), ImageFormat.Png);
					f.Close();
				}
				catch (Exception ex) { File.AppendAllText(Path.Combine(dir, "errors.txt"), theme.Id + ": " + ex + "\r\n"); }
			}
		});
		worker.SetApartmentState(ApartmentState.MTA);
		worker.Start();
		while (worker.IsAlive) Thread.Sleep(50);
	}

	static void Pump(int ms)
	{
		var end = DateTime.Now.AddMilliseconds(ms);
		while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(15); }
	}
}
#endif
