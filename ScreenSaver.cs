using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading;
using System.Net;
using System.Text;
using Microsoft.Win32;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace MusicScreenSaver
{
    #region Win32 API Definitions

    [StructLayout(LayoutKind.Sequential)]
    public struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    public static class Win32
    {
        // winmm.dll for Audio Capture
        [DllImport("winmm.dll")]
        public static extern int waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        public static extern int waveInPrepareHeader(IntPtr hwi, IntPtr lpMhdr, int cbwh);

        [DllImport("winmm.dll")]
        public static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr lpMhdr, int cbwh);

        [DllImport("winmm.dll")]
        public static extern int waveInAddBuffer(IntPtr hwi, IntPtr lpMhdr, int cbwh);

        [DllImport("winmm.dll")]
        public static extern int waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        public static extern int waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        public static extern int waveInClose(IntPtr hwi);

        // user32.dll for Screensaver Preview Window
        [DllImport("user32.dll")]
        public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    }

    #endregion

    #region Shared State

    public static class SharedState
    {
        public static double[] FftSmoothed = new double[64];
        public static object FftLock = new object();

        public static string Title = "";
        public static string Artist = "";
        public static Image AlbumArt = null;
        public static TimeSpan CurrentPosition = TimeSpan.Zero;
        public static TimeSpan Duration = TimeSpan.Zero;
        public static DateTime LastUpdatedTime = DateTime.UtcNow;
        public static bool IsPlaying = false;
        public static object MediaLock = new object();

        public static Color ThemeColor = Color.FromArgb(0, 150, 255); // Default Cyberpunk Blue
        public static int Sensitivity = 50;
        public static int LpSize = 100;
        public static int LpBrightness = 100;
        public static int LpRotationSpeed = 100;

        private static AudioInput audioInput = null;
        private static Thread mediaThread = null;
        private static bool isRunning = false;
        public static bool IsSimulated = false;
        public static double AudioLevel = 0.0;

        public static void LoadSettings()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\MusicScreenSaver"))
                {
                    if (key != null)
                    {
                        int argb = (int)key.GetValue("ThemeColor", Color.FromArgb(0, 150, 255).ToArgb());
                        ThemeColor = Color.FromArgb(argb);
                        Sensitivity = (int)key.GetValue("Sensitivity", 50);
                        LpSize = (int)key.GetValue("LpSize", 100);
                        LpBrightness = (int)key.GetValue("LpBrightness", 100);
                        LpRotationSpeed = (int)key.GetValue("LpRotationSpeed", 100);
                    }
                }
            }
            catch { }
        }

        public static void SaveSettings()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\MusicScreenSaver"))
                {
                    if (key != null)
                    {
                        key.SetValue("ThemeColor", ThemeColor.ToArgb(), RegistryValueKind.DWord);
                        key.SetValue("Sensitivity", Sensitivity);
                        key.SetValue("LpSize", LpSize);
                        key.SetValue("LpBrightness", LpBrightness);
                        key.SetValue("LpRotationSpeed", LpRotationSpeed);
                    }
                }
            }
            catch { }
        }

        public static Color ColorFromAhsl(int alpha, float h, float s, float l)
        {
            float r = l, g = l, b = l;
            float v = (l <= 0.5f) ? (l * (1.0f + s)) : (l + s - l * s);
            if (v > 0)
            {
                float m = l + l - v;
                float sv = (v - m) / v;
                h /= 60.0f;
                int sex = (int)h;
                float fract = h - sex;
                float vsf = v * sv * fract;
                float mid1 = m + vsf;
                float vsf2 = v * sv * fract;
                float mid2 = v - vsf2;
                switch (sex)
                {
                    case 0: r = v; g = mid1; b = m; break;
                    case 1: r = mid2; g = v; b = m; break;
                    case 2: r = m; g = v; b = mid1; break;
                    case 3: r = m; g = mid2; b = v; break;
                    case 4: r = mid1; g = m; b = v; break;
                    case 5: r = v; g = m; b = mid2; break;
                }
            }
            return Color.FromArgb(alpha, (int)(r * 255), (int)(g * 255), (int)(b * 255));
        }

        public static Color GetSecondaryThemeColor()
        {
            float h = ThemeColor.GetHue();
            float s = ThemeColor.GetSaturation();
            float l = ThemeColor.GetBrightness();
            // Shift Hue by 150 degrees for a beautiful contrasting neon color
            float newH = (h + 150f) % 360f;
            return ColorFromAhsl(255, newH, s, l);
        }

        public static void StartThreads()
        {
            if (isRunning) return;
            isRunning = true;

            // Initialize Audio
            try
            {
                audioInput = new AudioInput(11025, 16, 1, 512);
                audioInput.DataAvailable += AudioInput_DataAvailable;
                audioInput.Start();
                IsSimulated = false;
            }
            catch
            {
                IsSimulated = true;
            }

            // Initialize Media Monitor
            mediaThread = new Thread(MediaLoop);
            mediaThread.IsBackground = true;
            mediaThread.Start();
        }

        public static void StopThreads()
        {
            isRunning = false;
            if (audioInput != null)
            {
                audioInput.Dispose();
                audioInput = null;
            }
            if (mediaThread != null && mediaThread.IsAlive)
            {
                mediaThread.Join(500);
            }
        }

        private static void AudioInput_DataAvailable(short[] samples)
        {
            int n = samples.Length;

            // Calculate raw audio level for silence detection
            double sumAbs = 0;
            for (int i = 0; i < n; i++)
            {
                sumAbs += Math.Abs(samples[i]);
            }
            double frameLevel = sumAbs / n;

            double[] re = new double[n];
            double[] im = new double[n];

            for (int i = 0; i < n; i++)
            {
                double window = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1)));
                re[i] = (samples[i] / 32768.0) * window;
                im[i] = 0.0;
            }

            FFT.Calculate(re, im);

            double[] magnitudes = new double[n / 2];
            for (int i = 0; i < n / 2; i++)
            {
                magnitudes[i] = Math.Sqrt(re[i] * re[i] + im[i] * im[i]) / (n / 2.0);
            }

            lock (FftLock)
            {
                AudioLevel = AudioLevel * 0.95 + frameLevel * 0.05;

                for (int i = 0; i < 64; i++)
                {
                    double startP = Math.Pow((double)i / 64, 1.5);
                    double endP = Math.Pow((double)(i + 1) / 64, 1.5);

                    int startBin = (int)(startP * (n / 2 - 2));
                    int endBin = (int)(endP * (n / 2 - 2));
                    if (endBin <= startBin) endBin = startBin + 1;

                    double sum = 0;
                    int count = 0;
                    for (int b = startBin; b < endBin; b++)
                    {
                        sum += magnitudes[b];
                        count++;
                    }
                    double avg = count > 0 ? sum / count : 0;

                    // Use Math.Sqrt to compress audio levels (acts as natural AGC/compressor, boosting quieter signals)
                    double val = Math.Sqrt(avg) * (Sensitivity / 50.0) * 8.0; // Increased raw multiplier from 5.0 to 8.0 for higher sensitivity
                    if (val > 1.0) val = 1.0;

                    FftSmoothed[i] = FftSmoothed[i] * 0.82 + val * 0.18;
                }
            }
        }

        private static void MediaLoop()
        {
            MediaMonitor monitor = null;
            try
            {
                monitor = new MediaMonitor();
            }
            catch { }

            while (isRunning)
            {
                if (monitor != null)
                {
                    var info = monitor.GetCurrentSessionInfo();
                    if (info != null)
                    {
                        lock (SharedState.MediaLock)
                        {
                            Title = info.Title;
                            Artist = info.Artist;
                            if (AlbumArt != null)
                            {
                                try { AlbumArt.Dispose(); } catch {}
                            }
                            AlbumArt = info.AlbumArt;
                            CurrentPosition = info.Position;
                            Duration = info.Duration;
                            LastUpdatedTime = DateTime.UtcNow;
                            IsPlaying = info.IsPlaying;
                        }
                    }
                    else
                    {
                        lock (SharedState.MediaLock)
                        {
                            Title = "";
                            Artist = "";
                            if (AlbumArt != null)
                            {
                                try { AlbumArt.Dispose(); } catch {}
                            }
                            AlbumArt = null;
                            CurrentPosition = TimeSpan.Zero;
                            Duration = TimeSpan.Zero;
                            IsPlaying = false;
                        }
                    }
                }
                Thread.Sleep(1000);
            }
        }

    }

    #endregion

    #region Audio Input P/Invoke Wrapper

    public class AudioInput : IDisposable
    {
        private IntPtr hWaveIn = IntPtr.Zero;
        private AutoResetEvent bufferEvent;
        private Thread captureThread;
        private bool isRunning;
        private IntPtr[] headerPointers;
        private GCHandle[] pinnedBuffers;
        private int bufferSize;
        private int bufferCount = 3;

        public event Action<short[]> DataAvailable;

        public AudioInput(int sampleRate, int bitsPerSample, int channels, int samplesPerBuffer)
        {
            bufferSize = samplesPerBuffer * (bitsPerSample / 8) * channels;
            bufferEvent = new AutoResetEvent(false);

            WAVEFORMATEX format = new WAVEFORMATEX();
            format.wFormatTag = 1; // WAVE_FORMAT_PCM
            format.nChannels = (ushort)channels;
            format.nSamplesPerSec = (uint)sampleRate;
            format.wBitsPerSample = (ushort)bitsPerSample;
            format.nBlockAlign = (ushort)(channels * (bitsPerSample / 8));
            format.nAvgBytesPerSec = format.nSamplesPerSec * format.nBlockAlign;
            format.cbSize = 0;

            int result = Win32.waveInOpen(out hWaveIn, unchecked((uint)-1), ref format, bufferEvent.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x00050000); // CALLBACK_EVENT
            if (result != 0)
            {
                throw new Exception("Failed to open default audio input device.");
            }

            headerPointers = new IntPtr[bufferCount];
            pinnedBuffers = new GCHandle[bufferCount];

            for (int i = 0; i < bufferCount; i++)
            {
                byte[] buffer = new byte[bufferSize];
                pinnedBuffers[i] = GCHandle.Alloc(buffer, GCHandleType.Pinned);

                WAVEHDR header = new WAVEHDR();
                header.lpData = pinnedBuffers[i].AddrOfPinnedObject();
                header.dwBufferLength = (uint)bufferSize;
                header.dwFlags = 0;

                headerPointers[i] = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEHDR)));
                Marshal.StructureToPtr(header, headerPointers[i], false);

                Win32.waveInPrepareHeader(hWaveIn, headerPointers[i], Marshal.SizeOf(typeof(WAVEHDR)));
                Win32.waveInAddBuffer(hWaveIn, headerPointers[i], Marshal.SizeOf(typeof(WAVEHDR)));
            }
        }

        public void Start()
        {
            if (isRunning) return;
            isRunning = true;
            Win32.waveInStart(hWaveIn);

            captureThread = new Thread(CaptureLoop);
            captureThread.IsBackground = true;
            captureThread.Start();
        }

        public void Stop()
        {
            if (!isRunning) return;
            isRunning = false;
            Win32.waveInStop(hWaveIn);
            bufferEvent.Set();
            if (captureThread != null && captureThread.IsAlive)
            {
                captureThread.Join(500);
            }
        }

        private void CaptureLoop()
        {
            while (isRunning)
            {
                bufferEvent.WaitOne();
                if (!isRunning) break;

                for (int i = 0; i < bufferCount; i++)
                {
                    if (headerPointers[i] != IntPtr.Zero)
                    {
                        WAVEHDR header = (WAVEHDR)Marshal.PtrToStructure(headerPointers[i], typeof(WAVEHDR));

                        if ((header.dwFlags & 0x00000001) != 0) // WHDR_DONE
                        {
                            byte[] data = (byte[])pinnedBuffers[i].Target;
                            short[] samples = new short[data.Length / 2];
                            System.Buffer.BlockCopy(data, 0, samples, 0, data.Length);

                            if (DataAvailable != null)
                            {
                                DataAvailable(samples);
                            }

                            header.dwFlags &= unchecked((uint)~0x00000001); // Clear WHDR_DONE
                            Marshal.StructureToPtr(header, headerPointers[i], false);

                            Win32.waveInAddBuffer(hWaveIn, headerPointers[i], Marshal.SizeOf(typeof(WAVEHDR)));
                        }
                    }
                }
            }
        }

        public void Dispose()
        {
            Stop();
            if (hWaveIn != IntPtr.Zero)
            {
                for (int i = 0; i < bufferCount; i++)
                {
                    if (headerPointers[i] != IntPtr.Zero)
                    {
                        Win32.waveInUnprepareHeader(hWaveIn, headerPointers[i], Marshal.SizeOf(typeof(WAVEHDR)));
                        Marshal.FreeHGlobal(headerPointers[i]);
                        headerPointers[i] = IntPtr.Zero;
                    }
                    if (pinnedBuffers[i].IsAllocated)
                    {
                        pinnedBuffers[i].Free();
                    }
                }
                Win32.waveInClose(hWaveIn);
                hWaveIn = IntPtr.Zero;
            }
            if (bufferEvent != null)
            {
                bufferEvent.Close();
            }
        }
    }

    #endregion

    #region Fast Fourier Transform

    public static class FFT
    {
        public static void Calculate(double[] re, double[] im)
        {
            int n = re.Length;
            int bits = (int)Math.Log(n, 2);
            for (int i = 0; i < n; i++)
            {
                int j = ReverseBits(i, bits);
                if (j > i)
                {
                    double temp = re[i]; re[i] = re[j]; re[j] = temp;
                    temp = im[i]; im[i] = im[j]; im[j] = temp;
                }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = 2 * Math.PI / len;
                double wpr = Math.Cos(ang);
                double wpi = -Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    double wr = 1.0;
                    double wi = 0.0;
                    for (int j = 0; j < len / 2; j++)
                    {
                        int u = i + j;
                        int v = i + j + len / 2;
                        double tr = re[v] * wr - im[v] * wi;
                        double ti = re[v] * wi + im[v] * wr;
                        re[v] = re[u] - tr;
                        im[v] = im[u] - ti;
                        re[u] += tr;
                        im[u] += ti;
                        double nextWr = wr * wpr - wi * wpi;
                        wi = wr * wpi + wi * wpr;
                        wr = nextWr;
                    }
                }
            }
        }

        private static int ReverseBits(int val, int width)
        {
            int res = 0;
            for (int i = 0; i < width; i++)
            {
                res = (res << 1) | (val & 1);
                val >>= 1;
            }
            return res;
        }
    }

    #endregion

    #region Media Monitor (GSMTC via WinRT)

    public class MediaSessionInfo
    {
        public string Title { get; set; }
        public string Artist { get; set; }
        public Image AlbumArt { get; set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; }
        public bool IsPlaying { get; set; }
    }

    public class MediaMonitor
    {
        private GlobalSystemMediaTransportControlsSessionManager _manager;

        private static TResult WaitForAsyncOperation<TResult>(Windows.Foundation.IAsyncOperation<TResult> operation, int timeoutMs)
        {
            int elapsed = 0;
            while (operation.Status == Windows.Foundation.AsyncStatus.Started)
            {
                Thread.Sleep(10);
                elapsed += 10;
                if (elapsed >= timeoutMs) break;
            }
            return operation.GetResults();
        }

        public MediaMonitor()
        {
            try
            {
                var op = GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _manager = WaitForAsyncOperation(op, 1000);
            }
            catch { }
        }

        public MediaSessionInfo GetCurrentSessionInfo()
        {
            if (_manager == null) return null;
            try
            {
                var session = _manager.GetCurrentSession();
                if (session == null) return null;

                var propOp = session.TryGetMediaPropertiesAsync();
                var props = WaitForAsyncOperation(propOp, 800);

                var timeline = session.GetTimelineProperties();
                var playbackInfo = session.GetPlaybackInfo();

                Image art = null;
                if (props.Thumbnail != null)
                {
                    try
                    {
                        var streamOp = props.Thumbnail.OpenReadAsync();
                        var winrtStream = WaitForAsyncOperation(streamOp, 800);
                        if (winrtStream != null && winrtStream.Size > 0)
                        {
                            byte[] bytes = new byte[(int)winrtStream.Size];
                            using (var reader = new Windows.Storage.Streams.DataReader(winrtStream))
                            {
                                var loadOp = reader.LoadAsync((uint)winrtStream.Size);
                                WaitForAsyncOperation(loadOp, 800);
                                reader.ReadBytes(bytes);
                            }
                            using (var ms = new System.IO.MemoryStream(bytes))
                            {
                                art = Image.FromStream(ms);
                            }
                        }
                    }
                    catch { }
                }

                bool playing = playbackInfo != null && playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                return new MediaSessionInfo
                {
                    Title = props.Title,
                    Artist = props.Artist,
                    AlbumArt = art,
                    Position = timeline.Position,
                    Duration = timeline.EndTime,
                    IsPlaying = playing
                };
            }
            catch
            {
                return null;
            }
        }
    }

    #endregion

    #region Star Class

    public class Star
    {
        public double X, Y, Z;
        public double Speed;
    }

    #endregion

    #region Screensaver Form

    public class ScreenSaverForm : Form
    {
        private bool isPreview = false;
        private Point mouseLocation;
        private bool mouseStarted = false;
        private System.Windows.Forms.Timer renderTimer;
        private DateTime startTime;
        private float spinAngle = 0f;
        private List<Star> stars = new List<Star>();
        private const int StarCount = 70;
        private const double Fov = 350.0;

        public ScreenSaverForm(Screen screen)
        {
            InitializeComponent();
            this.Bounds = screen.Bounds;
            this.StartPosition = FormStartPosition.Manual;
            this.FormBorderStyle = FormBorderStyle.None;
            this.TopMost = true;
            this.BackColor = Color.Black;
            this.ShowInTaskbar = false;
            this.DoubleBuffered = true;
            this.isPreview = false;
        }

        public ScreenSaverForm(IntPtr parentHwnd)
        {
            InitializeComponent();

            Win32.SetParent(this.Handle, parentHwnd);

            int style = Win32.GetWindowLong(this.Handle, -16); // GWL_STYLE
            style |= 0x40000000; // WS_CHILD
            Win32.SetWindowLong(this.Handle, -16, style);

            RECT rect;
            Win32.GetClientRect(parentHwnd, out rect);
            this.Size = new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
            this.Location = new Point(0, 0);

            this.isPreview = true;
            this.DoubleBuffered = true;
        }

        private void InitializeComponent()
        {
            this.SuspendLayout();
            this.Name = "ScreenSaverForm";
            this.Text = "Music Screen Saver";
            this.Load += new System.EventHandler(this.ScreenSaverForm_Load);
            this.FormClosing += new System.Windows.Forms.FormClosingEventHandler(this.ScreenSaverForm_Closing);
            this.ResumeLayout(false);
        }

        private void ScreenSaverForm_Load(object sender, EventArgs e)
        {
            InitializeStarfield();
            startTime = DateTime.Now;

            renderTimer = new System.Windows.Forms.Timer();
            renderTimer.Interval = 16; // ~60 FPS
            renderTimer.Tick += (s, ev) => this.Invalidate();
            renderTimer.Start();

            this.MouseMove += ScreenSaverForm_MouseMove;
            this.MouseDown += Form_CloseInput;
            this.KeyDown += Form_CloseInput;

            if (!isPreview)
            {
                Cursor.Hide();
            }
        }

        private void ScreenSaverForm_Closing(object sender, FormClosingEventArgs e)
        {
            if (renderTimer != null)
            {
                renderTimer.Stop();
                renderTimer.Dispose();
            }
            if (!isPreview)
            {
                Cursor.Show();
            }
        }

        private void ScreenSaverForm_MouseMove(object sender, MouseEventArgs e)
        {
            if (isPreview) return;

            if ((DateTime.Now - startTime).TotalMilliseconds < 1000)
            {
                mouseLocation = e.Location;
                return;
            }

            if (!mouseStarted)
            {
                mouseLocation = e.Location;
                mouseStarted = true;
            }
            else
            {
                if (Math.Abs(e.X - mouseLocation.X) > 12 || Math.Abs(e.Y - mouseLocation.Y) > 12)
                {
                    try
                    {
                        System.IO.File.WriteAllText(@"C:\Code\MusicScreenSaver\exit_log.txt", 
                            string.Format("MouseMove triggered. Start: {0},{1}, Current: {2},{3}, Delta: {4},{5}", 
                                mouseLocation.X, mouseLocation.Y, e.X, e.Y, Math.Abs(e.X - mouseLocation.X), Math.Abs(e.Y - mouseLocation.Y)));
                    }
                    catch {}
                    Application.Exit();
                }
            }
        }

        private void Form_CloseInput(object sender, EventArgs e)
        {
            if (!isPreview)
            {
                try
                {
                    System.IO.File.WriteAllText(@"C:\Code\MusicScreenSaver\exit_log.txt", "Form_CloseInput triggered: MouseClick or KeyPress.");
                }
                catch {}
                Application.Exit();
            }
        }

        private void InitializeStarfield()
        {
            var rand = new Random();
            for (int i = 0; i < StarCount; i++)
            {
                stars.Add(new Star
                {
                    X = (rand.NextDouble() - 0.5) * 2000.0,
                    Y = (rand.NextDouble() - 0.5) * 2000.0,
                    Z = rand.NextDouble() * 1000.0 + 1.0,
                    Speed = rand.NextDouble() * 1.5 + 0.5
                });
            }
        }

        private void UpdateAndDrawStarfield(Graphics g, int width, int height, double bass)
        {
            var rand = new Random();
            int centerX = width / 2;
            int centerY = height / 2;

            foreach (var star in stars)
            {
                star.Z -= star.Speed * (1.0 + bass * 4.0);
                if (star.Z <= 0)
                {
                    star.Z = 1000.0;
                    star.X = (rand.NextDouble() - 0.5) * 2000.0;
                    star.Y = (rand.NextDouble() - 0.5) * 2000.0;
                }

                double px = centerX + (star.X / star.Z) * Fov;
                double py = centerY + (star.Y / star.Z) * Fov;

            if (px >= 0 && px < width && py >= 0 && py < height)
                {
                    float size = (float)((1.0 - star.Z / 1000.0) * 3.5);
                    if (size < 0.8f) size = 0.8f;

                    int alpha = (int)((1.0 - star.Z / 1000.0) * 255);
                    if (alpha < 0) alpha = 0;
                    if (alpha > 255) alpha = 255;

                    using (var brush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255)))
                    {
                        g.FillEllipse(brush, (float)px - size / 2, (float)py - size / 2, size, size);
                    }
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                base.OnPaint(e);

                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Black);

            int width = this.ClientSize.Width;
            int height = this.ClientSize.Height;

            double time = (DateTime.Now - startTime).TotalSeconds;

            // Generate Simulated Audio if active (no recording device available)
            if (SharedState.IsSimulated)
            {
                double simTime = DateTime.Now.Ticks / 10000000.0;
                lock (SharedState.FftLock)
                {
                    for (int i = 0; i < 64; i++)
                    {
                        double simVal = Math.Abs(Math.Sin(simTime * 2.5 + i * 0.12)) * 0.35
                                      + Math.Abs(Math.Cos(simTime * 0.9 - i * 0.05)) * 0.25;
                        simVal += (new Random(i + (int)(simTime * 8) % 1000).NextDouble() * 0.1);
                        if (simVal > 1.0) simVal = 1.0;
                        SharedState.FftSmoothed[i] = SharedState.FftSmoothed[i] * 0.85 + simVal * 0.15;
                    }
                }
            }

            // Calculate Bass for pulsation
            double bass = 0;
            lock (SharedState.FftLock)
            {
                for (int i = 0; i < 6; i++)
                {
                    bass += SharedState.FftSmoothed[i];
                }
                bass /= 6.0;
            }

            // Draw Background Starfield
            UpdateAndDrawStarfield(g, width, height, bass);

            // Calculate drifting Hub position (OLED Burn-in prevention)
            double tX = time * 0.11;
            double tY = time * 0.08;
            int marginX = 220;
            int marginY = 250;

            int hubX = (width > marginX * 2) ? (width / 2) + (int)(Math.Sin(tX) * (width / 2 - marginX)) : width / 2;
            int hubY = (height > marginY * 2) ? (height / 2) + (int)(Math.Cos(tY) * (height / 2 - marginY)) : height / 2;

            if (isPreview)
            {
                hubX = width / 2;
                hubY = height / 2;
            }

            // Get the current theme color for drawing
            Color themeColor = SharedState.ThemeColor;

            // Draw Vinyl CD (Rotate)
            spinAngle += (0.8f + (float)(bass * 1.5)) * (SharedState.LpRotationSpeed / 100.0f);
            if (spinAngle >= 360.0f) spinAngle -= 360.0f;

            g.TranslateTransform(hubX, hubY);

            double currentCdRadius = SharedState.LpSize + bass * (SharedState.LpSize * 0.1);
            float artSize = (float)currentCdRadius * 1.3f; // Artwork is 1.3x CD radius (65% of LP radius)

            // Draw dark vinyl record background
            int vinylVal = Math.Max(0, Math.Min(255, (int)(18 * (SharedState.LpBrightness / 100.0))));
            using (var vinylBrush = new SolidBrush(Color.FromArgb(vinylVal, vinylVal, vinylVal)))
            {
                g.FillEllipse(vinylBrush, (float)(-currentCdRadius), (float)(-currentCdRadius), (float)(currentCdRadius * 2), (float)(currentCdRadius * 2));
            }

            // Calculate low-mid (bass/low-mid) and mid-high (treble/mid-high) levels from FFT
            double lowMidSum = 0;
            int lowMidCount = 0;
            double midHighSum = 0;
            int midHighCount = 0;

            lock (SharedState.FftLock)
            {
                // Low-mid frequencies: index 1 to 20
                for (int i = 1; i <= 20; i++)
                {
                    lowMidSum += SharedState.FftSmoothed[i];
                    lowMidCount++;
                }
                // Mid-high frequencies: index 21 to 55
                for (int i = 21; i <= 55; i++)
                {
                    midHighSum += SharedState.FftSmoothed[i];
                    midHighCount++;
                }
            }

            double lowMidLevel = lowMidCount > 0 ? (lowMidSum / lowMidCount) : 0;
            double midHighLevel = midHighCount > 0 ? (midHighSum / midHighCount) : 0;

            // Scale and apply squared scaling to restore dynamic range (since FFT input was already square-rooted)
            // Increased the multiplier from 4.5 to 7.0 for higher sensitivity and punchier peaks
            double lowMidGlow = Math.Min(1.0, Math.Pow(lowMidLevel, 2.0) * 7.0);
            double midHighGlow = Math.Min(1.0, Math.Pow(midHighLevel, 2.0) * 7.0);

            // Combined audio glow intensity to expand uniformly in all directions
            double glowIntensity = Math.Max(lowMidGlow, midHighGlow);

            // Draw glowing radial gradient on the vinyl record surface (underneath grooves, but above black background)
            if (glowIntensity > 0.01)
            {
                double innerRadius = artSize * 0.5;
                double outerRadius = currentCdRadius - 2.0;
                Color secondaryColor = SharedState.GetSecondaryThemeColor();

                int alpha = (int)(glowIntensity * 160); // Max opacity 160 for a bright, vivid halo
                double currentLineOuter = innerRadius + (outerRadius - innerRadius) * glowIntensity;

                if (alpha > 3)
                {
                    // Draw 180 radial lines to cover 360 degrees seamlessly (2 degrees per step)
                    for (int angleDeg = 0; angleDeg < 360; angleDeg += 2)
                    {
                        double rad = angleDeg * (Math.PI / 180.0);
                        
                        // wBass and wTreble are used to interpolate color around the circle (maintaining the gorgeous two-tone theme)
                        double wBass = (1.0 + Math.Sin(rad)) / 2.0;
                        double wTreble = (1.0 - Math.Sin(rad)) / 2.0;

                        double brFactor = SharedState.LpBrightness / 100.0;
                        int red = Math.Max(0, Math.Min(255, (int)((themeColor.R * wBass + secondaryColor.R * wTreble) * brFactor)));
                        int green = Math.Max(0, Math.Min(255, (int)((themeColor.G * wBass + secondaryColor.G * wTreble) * brFactor)));
                        int blue = Math.Max(0, Math.Min(255, (int)((themeColor.B * wBass + secondaryColor.B * wTreble) * brFactor)));

                        using (var glowPen = new Pen(Color.FromArgb(alpha, red, green, blue), 4.2f))
                        {
                            float x1 = (float)(innerRadius * Math.Cos(rad));
                            float y1 = (float)(innerRadius * Math.Sin(rad));
                            float x2 = (float)(currentLineOuter * Math.Cos(rad));
                            float y2 = (float)(currentLineOuter * Math.Sin(rad));
                            g.DrawLine(glowPen, x1, y1, x2, y2);
                        }
                    }
                }
            }

            g.RotateTransform(spinAngle);

            // Draw concentric vinyl groove lines
            int grooveVal = Math.Max(0, Math.Min(255, (int)(32 * (SharedState.LpBrightness / 100.0))));
            using (var groovePen = new Pen(Color.FromArgb(grooveVal, grooveVal, grooveVal), 1f))
            {
                for (double r = currentCdRadius - 5.0; r > artSize * 0.5; r -= 6.0)
                {
                    g.DrawEllipse(groovePen, (float)(-r), (float)(-r), (float)(r * 2), (float)(r * 2));
                }
            }

            // Get Current Media Properties
            Image art = null;
            string title = "";
            string artist = "";
            bool isPlaying = false;
            TimeSpan playPos = TimeSpan.Zero;

            lock (SharedState.MediaLock)
            {
                if (SharedState.AlbumArt != null)
                {
                    try { art = (Image)SharedState.AlbumArt.Clone(); } catch {}
                }
                title = SharedState.Title;
                artist = SharedState.Artist;
                isPlaying = SharedState.IsPlaying;

                if (isPlaying)
                {
                    TimeSpan elapsed = DateTime.UtcNow - SharedState.LastUpdatedTime;
                    playPos = SharedState.CurrentPosition + elapsed;
                    if (playPos > SharedState.Duration) playPos = SharedState.Duration;
                }
            }

            if (art != null)
            {
                int roundedSize = (int)Math.Ceiling(artSize);
                if (roundedSize > 0)
                {
                    using (Bitmap bmp = new Bitmap(roundedSize, roundedSize))
                    {
                        using (Graphics gr = Graphics.FromImage(bmp))
                        {
                            gr.SmoothingMode = SmoothingMode.AntiAlias;
                            gr.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            gr.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            gr.Clear(Color.Transparent);

                            using (var path = new GraphicsPath())
                            {
                                path.AddEllipse(0, 0, roundedSize, roundedSize);
                                gr.SetClip(path);
                                gr.DrawImage(art, 0, 0, roundedSize, roundedSize);
                            }
                        }
                        
                        // Draw the pre-rendered smooth circular album art on the main screen
                        g.DrawImage(bmp, -artSize / 2, -artSize / 2, artSize, artSize);
                    }
                }

                // Draw a very subtle, soft anti-aliased border to blend the artwork edge smoothly with the vinyl record
                using (var borderPen = new Pen(Color.FromArgb(20, 20, 20), 1.5f))
                {
                    g.DrawEllipse(borderPen, -artSize / 2, -artSize / 2, artSize, artSize);
                }

                // Black semi-transparent overlay to dim the bright artwork (OLED-friendly + adjustable)
                int dimAlpha = Math.Max(0, Math.Min(255, (int)(255 - (255 - 100) * (SharedState.LpBrightness / 100.0))));
                using (var dimBrush = new SolidBrush(Color.FromArgb(dimAlpha, 0, 0, 0)))
                {
                    g.FillEllipse(dimBrush, -artSize / 2, -artSize / 2, artSize, artSize);
                }
                try { art.Dispose(); } catch {}
            }
            else
            {
                // Default record center label
                int labelVal = Math.Max(0, Math.Min(255, (int)(24 * (SharedState.LpBrightness / 100.0))));
                using (var labelBrush = new SolidBrush(Color.FromArgb(labelVal, labelVal, labelVal)))
                {
                    g.FillEllipse(labelBrush, -artSize / 2, -artSize / 2, artSize, artSize);
                }
                int borderVal = Math.Max(0, Math.Min(255, (int)(40 * (SharedState.LpBrightness / 100.0))));
                using (var borderPen = new Pen(Color.FromArgb(borderVal, borderVal, borderVal), 1f))
                {
                    g.DrawEllipse(borderPen, -artSize / 2 + 3, -artSize / 2 + 3, artSize - 6, artSize - 6);
                }
                using (var noteFont = new Font("Segoe UI", (float)(artSize * 0.22), FontStyle.Bold))
                using (var noteBrush = new SolidBrush(Color.FromArgb(Math.Max(0, Math.Min(255, (int)(80 * (SharedState.LpBrightness / 100.0)))), themeColor.R, themeColor.G, themeColor.B)))
                using (var sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("♫", noteFont, noteBrush, 0, 0, sf);
                }
            }

            // Vinyl center hole
            using (var holeBrush = new SolidBrush(Color.Black))
            {
                g.FillEllipse(holeBrush, -6f, -6f, 12f, 12f);
            }

            g.ResetTransform();

            // Draw Text Details (only in full screensaver mode)
            if (!isPreview)
            {
                using (var sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;

                    if (!string.IsNullOrEmpty(title))
                    {
                        // Song Title
                        using (var titleFont = new Font("Segoe UI", 12f, FontStyle.Bold))
                        using (var titleBrush = new SolidBrush(Color.FromArgb(230, 230, 230)))
                        {
                            g.DrawString(title, titleFont, titleBrush, hubX, (float)(hubY + currentCdRadius + 30.0), sf);
                        }

                        // Artist Name
                        using (var artistFont = new Font("Segoe UI", 9.5f, FontStyle.Regular))
                        using (var artistBrush = new SolidBrush(Color.FromArgb(170, 170, 170)))
                        {
                            g.DrawString(artist, artistFont, artistBrush, hubX, (float)(hubY + currentCdRadius + 52.0), sf);
                        }
                    }
                    else
                    {
                        // Waiting for media session (Idle)
                        using (var idleFont = new Font("Segoe UI", 9.5f, FontStyle.Regular))
                        using (var idleBrush = new SolidBrush(Color.FromArgb(200, 200, 200)))
                        {
                            g.DrawString("Playing music to visualize...", idleFont, idleBrush, hubX, (float)(hubY + currentCdRadius + 40.0), sf);
                        }
                    }
                }
            }
            }
            catch (Exception ex)
            {
                try
                {
                    System.IO.File.WriteAllText(@"C:\Code\MusicScreenSaver\debug_log.txt", ex.ToString());
                }
                catch {}
            }
        }
    }

    #endregion

    #region Settings Form

    public class SettingsForm : Form
    {
        private Panel pnlColor;
        private Button btnColor;
        private TrackBar tbSensitivity;
        private TrackBar tbLpSize;
        private TrackBar tbLpBrightness;
        private TrackBar tbLpRotationSpeed;
        private Button btnSave;
        private Button btnCancel;
        private Color selectedColor;

        public SettingsForm()
        {
            this.Text = "Music Screen Saver Settings";
            this.Width = 360;
            this.Height = 350;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(30, 30, 30);
            this.ForeColor = Color.White;

            selectedColor = SharedState.ThemeColor;

            Label lblColor = new Label() { Text = "Theme Color:", Left = 20, Top = 20, Width = 100, ForeColor = Color.White };
            pnlColor = new Panel() { Left = 130, Top = 18, Width = 35, Height = 23, BorderStyle = BorderStyle.FixedSingle, BackColor = selectedColor };
            btnColor = new Button() { Text = "Select Color...", Left = 175, Top = 17, Width = 115, Height = 25, BackColor = Color.FromArgb(50, 50, 50), ForeColor = Color.White };
            btnColor.Click += BtnColor_Click;

            Label lblSens = new Label() { Text = "Sensitivity:", Left = 20, Top = 60, Width = 100, ForeColor = Color.White };
            tbSensitivity = new TrackBar() { Left = 130, Top = 58, Width = 160, Minimum = 0, Maximum = 100, TickStyle = TickStyle.None };
            tbSensitivity.Value = Math.Max(tbSensitivity.Minimum, Math.Min(tbSensitivity.Maximum, SharedState.Sensitivity));

            Label lblLpSize = new Label() { Text = "LP Base Size:", Left = 20, Top = 100, Width = 100, ForeColor = Color.White };
            tbLpSize = new TrackBar() { Left = 130, Top = 98, Width = 160, Minimum = 10, Maximum = 190, TickStyle = TickStyle.None };
            tbLpSize.Value = Math.Max(tbLpSize.Minimum, Math.Min(tbLpSize.Maximum, SharedState.LpSize));

            Label lblLpBright = new Label() { Text = "LP Brightness:", Left = 20, Top = 140, Width = 100, ForeColor = Color.White };
            tbLpBrightness = new TrackBar() { Left = 130, Top = 138, Width = 160, Minimum = 0, Maximum = 200, TickStyle = TickStyle.None };
            tbLpBrightness.Value = Math.Max(tbLpBrightness.Minimum, Math.Min(tbLpBrightness.Maximum, SharedState.LpBrightness));

            Label lblLpRotSpeed = new Label() { Text = "LP Spin Speed:", Left = 20, Top = 180, Width = 100, ForeColor = Color.White };
            tbLpRotationSpeed = new TrackBar() { Left = 130, Top = 178, Width = 160, Minimum = 0, Maximum = 200, TickStyle = TickStyle.None };
            tbLpRotationSpeed.Value = Math.Max(tbLpRotationSpeed.Minimum, Math.Min(tbLpRotationSpeed.Maximum, SharedState.LpRotationSpeed));

            btnSave = new Button() { Text = "Save", Left = 75, Top = 250, Width = 90, Height = 30, DialogResult = DialogResult.OK, BackColor = Color.FromArgb(50, 50, 50), ForeColor = Color.White };
            btnCancel = new Button() { Text = "Cancel", Left = 185, Top = 250, Width = 90, Height = 30, DialogResult = DialogResult.Cancel, BackColor = Color.FromArgb(50, 50, 50), ForeColor = Color.White };

            this.Controls.Add(lblColor);
            this.Controls.Add(pnlColor);
            this.Controls.Add(btnColor);
            this.Controls.Add(lblSens);
            this.Controls.Add(tbSensitivity);
            this.Controls.Add(lblLpSize);
            this.Controls.Add(tbLpSize);
            this.Controls.Add(lblLpBright);
            this.Controls.Add(tbLpBrightness);
            this.Controls.Add(lblLpRotSpeed);
            this.Controls.Add(tbLpRotationSpeed);
            this.Controls.Add(btnSave);
            this.Controls.Add(btnCancel);

            btnSave.Click += BtnSave_Click;
            btnCancel.Click += BtnCancel_Click;
        }

        private void BtnColor_Click(object sender, EventArgs e)
        {
            using (var cd = new ColorDialog())
            {
                cd.Color = selectedColor;
                if (cd.ShowDialog() == DialogResult.OK)
                {
                    selectedColor = cd.Color;
                    pnlColor.BackColor = cd.Color;
                }
            }
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            SharedState.ThemeColor = selectedColor;
            SharedState.Sensitivity = tbSensitivity.Value;
            SharedState.LpSize = tbLpSize.Value;
            SharedState.LpBrightness = tbLpBrightness.Value;
            SharedState.LpRotationSpeed = tbLpRotationSpeed.Value;
            SharedState.SaveSettings();
            this.Close();
        }

        private void BtnCancel_Click(object sender, EventArgs e)
        {
            this.Close();
        }
    }

    #endregion

    #region Main Program Entry Point

    public static class Program
    {
        public static List<Form> ActiveForms = new List<Form>();

        private static void LogCrash(Exception ex)
        {
            try
            {
                string logPath = @"C:\Code\MusicScreenSaver\crash_log.txt";
                System.IO.File.WriteAllText(logPath, ex.ToString());
            }
            catch {}
        }

        [STAThread]
        static void Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogCrash(e.ExceptionObject as Exception);
            Application.ThreadException += (s, e) => LogCrash(e.Exception);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            SharedState.LoadSettings();

            if (args.Length > 0)
            {
                string firstArg = args[0].ToLower().Trim();
                string argType = firstArg;
                string handleStr = "";

                if (firstArg.Length >= 2)
                {
                    argType = firstArg.Substring(0, 2);
                    if (firstArg.Length > 3 && firstArg[2] == ':')
                    {
                        handleStr = firstArg.Substring(3);
                    }
                    else if (args.Length > 1)
                    {
                        handleStr = args[1];
                    }
                }

                if (argType == "/s")
                {
                    // Run Screen Saver
                    SharedState.StartThreads();
                    foreach (Screen screen in Screen.AllScreens)
                    {
                        ScreenSaverForm form = new ScreenSaverForm(screen);
                        ActiveForms.Add(form);
                        form.Show();
                    }
                    Application.Run();
                    SharedState.StopThreads();
                }
                else if (argType == "/c")
                {
                    // Show Settings
                    Application.Run(new SettingsForm());
                }
                else if (argType == "/p")
                {
                    // Run Preview Mode
                    long handleVal;
                    if (!string.IsNullOrEmpty(handleStr) && long.TryParse(handleStr, out handleVal))
                    {
                        IntPtr parentHwnd = new IntPtr(handleVal);
                        SharedState.StartThreads();
                        Application.Run(new ScreenSaverForm(parentHwnd));
                        SharedState.StopThreads();
                    }
                    else
                    {
                        // Fallback to fullscreen if handle invalid
                        SharedState.StartThreads();
                        foreach (Screen screen in Screen.AllScreens)
                        {
                            ScreenSaverForm form = new ScreenSaverForm(screen);
                            ActiveForms.Add(form);
                            form.Show();
                        }
                        Application.Run();
                        SharedState.StopThreads();
                    }
                }
                else
                {
                    // Default to Settings
                    Application.Run(new SettingsForm());
                }
            }
            else
            {
                // Default to Settings
                Application.Run(new SettingsForm());
            }
        }
    }

    #endregion
}
