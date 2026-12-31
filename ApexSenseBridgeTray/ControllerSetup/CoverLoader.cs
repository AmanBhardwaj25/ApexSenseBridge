using ApexSenseBridgeTray.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Library covers: local files, decoded at display size off the UI thread.
    internal sealed class CoverLoader
    {
        private const long MaximumBytes = 20 * 1024 * 1024;
        private readonly BoundedLruCache<string, ImageSource> cache =
            new BoundedLruCache<string, ImageSource>(160, StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim workers = new SemaphoreSlim(3);

        // Calls done on the dispatcher, at once when the cover is cached. wanted is
        // asked before decoding, so tiles scrolled away cost nothing.
        internal void Load(string path, int width, Dispatcher dispatcher, Func<bool> wanted, Action<ImageSource> done)
        {
            if (string.IsNullOrEmpty(path)) return;
            var key = width + "|" + path;
            ImageSource image;
            bool cached;
            lock (cache) cached = cache.TryGet(key, out image);
            if (cached)
            {
                done(image);
                return;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                workers.Wait();
                try
                {
                    if (!wanted()) return;
                    var decoded = Decode(path, width);
                    if (decoded == null) return;
                    lock (cache) cache.Set(key, decoded);
                    dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => done(decoded)));
                }
                finally { workers.Release(); }
            });
        }

        internal static BitmapSource Decode(string path, int width)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > MaximumBytes) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = width;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            // Any unreadable or damaged picture leaves the tile with its title.
            catch (Exception) { return null; }
        }
    }
}
