using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.Cache;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Aperture_Desktop_Client
{
    internal sealed class LocationMap : Control
    {
        const int TileSize = 256;
        const double LatitudeLimit = 85.05112878;
        readonly Dictionary<Uri, Bitmap> tiles = new Dictionary<Uri, Bitmap>();
        readonly HashSet<Uri> pending = new HashSet<Uri>();
        readonly HashSet<Uri> failed = new HashSet<Uri>();
        readonly Timer refresh = new Timer { Interval = 180 };
        (double X, double Y) center;
        Point? dragStart;
        (double X, double Y) dragCenter;
        bool dragged;
        int zoom;
        double? latitude, longitude;

        public event Action<double, double> PinSelected;

        public LocationMap(double? latitude, double? longitude)
        {
            DoubleBuffered = true;
            BackColor = Color.FromArgb(229, 237, 240);
            AccessibleName = "Location map";
            Cursor = Cursors.Cross;
            zoom = latitude.HasValue && longitude.HasValue ? 14 : 2;
            center = Project(latitude ?? 25, longitude ?? 0);
            SetPin(latitude, longitude, false);
            refresh.Tick += (s, e) => { refresh.Stop(); LoadVisibleTiles(); };
            ResizeRedraw = true;
        }

        int WorldSize => TileSize << zoom;

        (double X, double Y) Project(double lat, double lon)
        {
            double radians = Math.Max(-LatitudeLimit, Math.Min(LatitudeLimit, lat)) * Math.PI / 180;
            return ((lon + 180) / 360 * WorldSize,
                (1 - Math.Log(Math.Tan(radians) + 1 / Math.Cos(radians)) / Math.PI) / 2 * WorldSize);
        }

        public void SetPin(double? lat, double? lon, bool recenter)
        {
            latitude = lat;
            longitude = lon;
            if (recenter && lat.HasValue && lon.HasValue)
            {
                zoom = Math.Max(zoom, 14);
                center = Project(lat.Value, lon.Value);
            }
            ViewChanged();
        }

        public void ZoomBy(int steps)
        {
            int next = Math.Max(1, Math.Min(19, zoom + steps));
            double scale = Math.Pow(2, next - zoom);
            center = (center.X * scale, center.Y * scale);
            zoom = next;
            ViewChanged();
        }

        void ViewChanged()
        {
            if (Disposing || IsDisposed) return;
            Invalidate();
            refresh.Stop();
            if (Visible && IsHandleCreated) refresh.Start();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ViewChanged();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (refresh != null) ViewChanged();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            ViewChanged();
        }

        IEnumerable<KeyValuePair<Uri, RectangleF>> VisibleTiles()
        {
            double left = center.X - Width / 2.0;
            double top = center.Y - Height / 2.0;
            int count = 1 << zoom;
            int firstX = (int)Math.Floor(left / TileSize);
            int firstY = Math.Max(0, (int)Math.Floor(top / TileSize));
            for (int y = firstY; y < count && y * TileSize < top + Height; y++)
            {
                for (int x = firstX; x * TileSize < left + Width; x++)
                {
                    int wrappedX = (x % count + count) % count;
                    var url = new Uri($"https://tile.openstreetmap.org/{zoom}/{wrappedX}/{y}.png");
                    yield return new KeyValuePair<Uri, RectangleF>(url,
                        new RectangleF((float)(x * TileSize - left), (float)(y * TileSize - top), TileSize, TileSize));
                }
            }
        }

        void LoadVisibleTiles()
        {
            if (!Visible || dragStart.HasValue) return;
            if (tiles.Count > 150)
            {
                foreach (var bitmap in tiles.Values) bitmap.Dispose();
                tiles.Clear();
            }

            foreach (var tile in VisibleTiles())
            {
                if (!tiles.ContainsKey(tile.Key) && !failed.Contains(tile.Key) && pending.Add(tile.Key))
                    LoadTile(tile.Key);
            }
        }

        async void LoadTile(Uri url)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.UserAgent = "ApertureDesktopClient/1.0";
                request.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.Default);
                using (var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(12)))
                using (timeout.Token.Register(request.Abort))
                using (var response = await request.GetResponseAsync())
                using (var stream = response.GetResponseStream())
                {
                    var bitmap = await Task.Run(() =>
                    {
                        using (var image = Image.FromStream(stream)) return new Bitmap(image);
                    });
                    if (IsDisposed) bitmap.Dispose();
                    else tiles.Add(url, bitmap);
                }
            }
            catch (Exception ex) when (ex is WebException || ex is ArgumentException ||
                ex is System.IO.IOException)
            {
                if (!IsDisposed) failed.Add(url);
            }
            finally
            {
                pending.Remove(url);
                if (!IsDisposed) Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            bool loaded = false;
            foreach (var tile in VisibleTiles())
            {
                if (!tiles.TryGetValue(tile.Key, out var bitmap)) continue;
                e.Graphics.DrawImage(bitmap, tile.Value);
                loaded = true;
            }
            if (!loaded)
            {
                string message = pending.Count > 0 || failed.Count == 0
                    ? "Loading map…" : "Map tiles unavailable. Enter coordinates below.";
                TextRenderer.DrawText(e.Graphics, message, Font, new Point(8, 8), ForeColor, BackColor);
            }

            if (!latitude.HasValue || !longitude.HasValue) return;
            var pin = Project(latitude.Value, longitude.Value);
            double offset = pin.X - center.X;
            float x = Width / 2f + (float)(offset - Math.Round(offset / WorldSize) * WorldSize);
            float y = (float)(Height / 2.0 + pin.Y - center.Y);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(DesktopTheme.Primary))
            {
                e.Graphics.FillPolygon(brush, new[] { new PointF(x - 9, y - 15),
                    new PointF(x + 9, y - 15), new PointF(x, y) });
                e.Graphics.FillEllipse(brush, x - 10, y - 28, 20, 20);
                e.Graphics.FillEllipse(Brushes.White, x - 4, y - 22, 8, 8);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragStart = e.Location;
            dragCenter = center;
            dragged = false;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragStart.HasValue) return;
            int dx = e.X - dragStart.Value.X;
            int dy = e.Y - dragStart.Value.Y;
            dragged |= Math.Abs(dx) >= 4 || Math.Abs(dy) >= 4;
            if (!dragged) return;
            center = (((dragCenter.X - dx) % WorldSize + WorldSize) % WorldSize,
                Math.Max(0, Math.Min(WorldSize, dragCenter.Y - dy)));
            ViewChanged();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !dragStart.HasValue) return;
            dragStart = null;
            Capture = false;
            if (dragged) ViewChanged();
            if (dragged || !ClientRectangle.Contains(e.Location)) return;

            double x = center.X + e.X - Width / 2.0;
            double y = Math.Max(0, Math.Min(WorldSize, center.Y + e.Y - Height / 2.0));
            double lon = ((x % WorldSize + WorldSize) % WorldSize) / WorldSize * 360 - 180;
            double lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * y / WorldSize))) * 180 / Math.PI;
            PinSelected?.Invoke(lat, lon);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) dragStart = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                refresh.Dispose();
                foreach (var bitmap in tiles.Values) bitmap.Dispose();
                tiles.Clear();
            }
            base.Dispose(disposing);
        }
    }
}
