#if !PUBLIC_BUILD
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ModManager;

// --shots <dir> --root <sandbox>: renders every tab of the main window in every theme to PNGs (DEVKIT build only).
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
					f.Location = MainForm.OffScreen;
					f.Size = new Size(1500, 900);
					f.ShowInTaskbar = false;
					f.Opacity = 0.01;   // invisible on screen, still rendered
					f.Show();
					Pump(2500);
					f.PrepareShot();
					Pump(800);
					foreach (string tab in f.ShotTabs)
					{
						f.ShotTab(tab);
						for (int i = 0; i < 100 && !f.ShotTabReady; i++) Pump(100);
						Pump(400);
						using var bmp = new Bitmap(f.Width, f.Height);
						f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
						bmp.Save(Path.Combine(dir, "theme_" + theme.Id + "_" + tab + ".png"), ImageFormat.Png);
					}
					foreach (var (one, two) in new[] { ("library", "deck"), ("environment", "deck"), ("library", "environment") })
						foreach (bool least in new[] { false, true })
						{
							f.Size = least ? f.MinimumSize : new Size(1920, 1030);
							f.ShotSplit(one, two);
							Pump(400);
							using var bmp = new Bitmap(f.Width, f.Height);
							f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
							bmp.Save(Path.Combine(dir, $"theme_{theme.Id}_split_{one}_{two}{(least ? "_small" : "")}.png"), ImageFormat.Png);
						}
					// the smallest window it can be
					f.Size = f.MinimumSize;
					Pump(300);
					using (var small = new Bitmap(f.Width, f.Height))
					{
						f.DrawToBitmap(small, new Rectangle(Point.Empty, f.Size));
						small.Save(Path.Combine(dir, "theme_" + theme.Id + "_small.png"), ImageFormat.Png);
					}
					if (f.ShotOdds() is Form odds)
						using (odds)
						{
							odds.Opacity = 0.01;
							(odds.StartPosition, odds.Location) = (FormStartPosition.Manual, MainForm.OffScreen);
							odds.Show(f);
							Pump(200);
							using var bmp = new Bitmap(odds.Width, odds.Height);
							odds.DrawToBitmap(bmp, new Rectangle(Point.Empty, odds.Size));
							bmp.Save(Path.Combine(dir, "theme_" + theme.Id + "_odds.png"), ImageFormat.Png);
						}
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
