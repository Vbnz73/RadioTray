using NAudio.Wave;
using NAudio.MediaFoundation;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RadioTray.Prototype
{
    /// <summary>
    /// Winamp-подобная визуализация звука системного выхода Windows.
    /// Захват идёт в фоне; отрисовка выполняется в UI-потоке с ограниченной частотой.
    /// </summary>
    public partial class VisualizerWindow : Window
    {
        private const int FftSize = 1024;
        private const int BarCount = 56;
        private readonly object _samplesLock = new object();
        private readonly double[] _samples = new double[FftSize];
        private readonly double[] _peakLevels = new double[BarCount];
        private readonly DispatcherTimer _renderTimer;
        private WasapiLoopbackCapture _capture;
        private int _writeIndex;
        private bool _captureStarted;

        public VisualizerWindow()
        {
            InitializeComponent();
            WindowLayoutManager.Attach(this, "Visualizer");
            _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _renderTimer.Tick += RenderTimer_Tick;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // WASAPI Loopback получает уже воспроизводимый Windows звук без второго плеера.
                _capture = new WasapiLoopbackCapture();
                _capture.DataAvailable += Capture_DataAvailable;
                _capture.RecordingStopped += Capture_RecordingStopped;
                _capture.StartRecording();
                _captureStarted = true;
                CaptureStatusText.Text = "Захват аудио Windows • 30 FPS";
                _renderTimer.Start();
            }
            catch (Exception ex)
            {
                CaptureStatusText.Text = "Не удалось подключиться к аудиовыходу";
                MessageBox.Show("Не удалось запустить визуализатор аудио.\n\n" + ex.Message,
                    "RadioTray — Visualiser", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Capture_DataAvailable(object sender, WaveInEventArgs e)
        {
            if (_capture == null || e.BytesRecorded <= 0)
                return;

            var format = _capture.WaveFormat;
            var bytesPerSample = Math.Max(1, format.BitsPerSample / 8);
            var frameSize = bytesPerSample * Math.Max(1, format.Channels);
            if (frameSize <= 0)
                return;

            lock (_samplesLock)
            {
                for (var offset = 0; offset + frameSize <= e.BytesRecorded; offset += frameSize)
                {
                    double mixed = 0;
                    for (var channel = 0; channel < Math.Max(1, format.Channels); channel++)
                    {
                        var sampleOffset = offset + channel * bytesPerSample;
                        double sample;
                        var extensible = format as WaveFormatExtensible;
                        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                            (extensible != null && extensible.SubFormat == AudioSubtypes.MFAudioFormat_Float);
                        if (isFloat && bytesPerSample == 4)
                            sample = BitConverter.ToSingle(e.Buffer, sampleOffset);
                        else if (format.BitsPerSample == 16)
                            sample = BitConverter.ToInt16(e.Buffer, sampleOffset) / 32768.0;
                        else if (format.BitsPerSample == 24)
                        {
                            var value = e.Buffer[sampleOffset] |
                                (e.Buffer[sampleOffset + 1] << 8) |
                                (e.Buffer[sampleOffset + 2] << 16);
                            if ((value & 0x800000) != 0) value |= unchecked((int)0xFF000000);
                            sample = value / 8388608.0;
                        }
                        else if (format.BitsPerSample == 32)
                            sample = BitConverter.ToInt32(e.Buffer, sampleOffset) / 2147483648.0;
                        else
                            sample = 0;

                        mixed += sample;
                    }

                    _samples[_writeIndex] = mixed / Math.Max(1, format.Channels);
                    _writeIndex = (_writeIndex + 1) % FftSize;
                }
            }
        }

        private void Capture_RecordingStopped(object sender, StoppedEventArgs e)
        {
            if (e.Exception != null)
                Dispatcher.BeginInvoke(new Action(() =>
                    CaptureStatusText.Text = "Захват аудио остановлен: " + e.Exception.Message));
        }

        private void RenderTimer_Tick(object sender, EventArgs e)
        {
            if (VisualCanvas.ActualWidth < 10 || VisualCanvas.ActualHeight < 10)
                return;

            var snapshot = GetSamplesSnapshot();
            if ((ModeComboBox.SelectedIndex == 2))
                DrawWaveform(snapshot);
            else
                DrawSpectrum(snapshot, ModeComboBox.SelectedIndex == 1);
        }

        private double[] GetSamplesSnapshot()
        {
            var result = new double[FftSize];
            lock (_samplesLock)
            {
                for (var i = 0; i < FftSize; i++)
                    result[i] = _samples[(_writeIndex + i) % FftSize];
            }
            return result;
        }

        private void DrawSpectrum(double[] samples, bool mirrored)
        {
            var real = new double[FftSize];
            var imaginary = new double[FftSize];
            for (var i = 0; i < FftSize; i++)
            {
                var window = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1));
                real[i] = samples[i] * window;
            }
            TransformFft(real, imaginary);

            var width = VisualCanvas.ActualWidth;
            var height = VisualCanvas.ActualHeight;
            var gap = 3.0;
            var barWidth = Math.Max(2, (width - gap * (BarCount - 1)) / BarCount);
            var brush = (Brush)FindResource("SpectrumBrush");
            VisualCanvas.Children.Clear();

            for (var bar = 0; bar < BarCount; bar++)
            {
                var low = Math.Max(1, (int)Math.Pow(2, 1 + bar * 8.0 / BarCount));
                var high = Math.Max(low + 1, (int)Math.Pow(2, 1 + (bar + 1) * 8.0 / BarCount));
                high = Math.Min(FftSize / 2, high);
                var magnitude = 0.0;
                for (var bin = low; bin < high; bin++)
                    magnitude = Math.Max(magnitude, Math.Sqrt(real[bin] * real[bin] + imaginary[bin] * imaginary[bin]) / FftSize);

                var level = Math.Min(1.0, magnitude * 30.0);
                _peakLevels[bar] = Math.Max(level, _peakLevels[bar] - 0.018);
                var barHeight = Math.Max(2, level * (mirrored ? height * 0.46 : height * 0.92));
                var x = bar * (barWidth + gap);

                var rect = new Rectangle
                {
                    Width = barWidth,
                    Height = barHeight,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = brush
                };
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, mirrored ? height / 2 - barHeight : height - barHeight);
                VisualCanvas.Children.Add(rect);

                var peak = new Rectangle { Width = barWidth, Height = 2, Fill = Brushes.White };
                var peakY = mirrored ? height / 2 - _peakLevels[bar] * height * 0.46 - 3
                                     : height - _peakLevels[bar] * height * 0.92 - 3;
                Canvas.SetLeft(peak, x);
                Canvas.SetTop(peak, Math.Max(0, peakY));
                VisualCanvas.Children.Add(peak);

                if (mirrored)
                {
                    var lower = new Rectangle
                    {
                        Width = barWidth, Height = barHeight, RadiusX = 2, RadiusY = 2, Fill = brush
                    };
                    Canvas.SetLeft(lower, x);
                    Canvas.SetTop(lower, height / 2);
                    VisualCanvas.Children.Add(lower);
                }
            }
        }

        private void DrawWaveform(double[] samples)
        {
            VisualCanvas.Children.Clear();
            var width = VisualCanvas.ActualWidth;
            var height = VisualCanvas.ActualHeight;
            var line = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromRgb(52, 211, 191)),
                StrokeThickness = 2,
                Points = new PointCollection()
            };

            var stride = 4;
            for (var i = 0; i < FftSize; i += stride)
            {
                var x = i * width / (FftSize - 1);
                var y = height / 2 - samples[i] * height * 0.42;
                line.Points.Add(new Point(x, y));
            }
            VisualCanvas.Children.Add(line);
        }

        private static void TransformFft(double[] real, double[] imaginary)
        {
            var n = real.Length;
            var j = 0;
            for (var i = 1; i < n; i++)
            {
                var bit = n >> 1;
                while ((j & bit) != 0)
                {
                    j ^= bit;
                    bit >>= 1;
                }
                j ^= bit;
                if (i < j)
                {
                    var temp = real[i]; real[i] = real[j]; real[j] = temp;
                    temp = imaginary[i]; imaginary[i] = imaginary[j]; imaginary[j] = temp;
                }
            }

            for (var length = 2; length <= n; length <<= 1)
            {
                var angle = -2.0 * Math.PI / length;
                var stepReal = Math.Cos(angle);
                var stepImaginary = Math.Sin(angle);
                for (var start = 0; start < n; start += length)
                {
                    var factorReal = 1.0;
                    var factorImaginary = 0.0;
                    for (var offset = 0; offset < length / 2; offset++)
                    {
                        var even = start + offset;
                        var odd = even + length / 2;
                        var oddReal = real[odd] * factorReal - imaginary[odd] * factorImaginary;
                        var oddImaginary = real[odd] * factorImaginary + imaginary[odd] * factorReal;
                        real[odd] = real[even] - oddReal;
                        imaginary[odd] = imaginary[even] - oddImaginary;
                        real[even] += oddReal;
                        imaginary[even] += oddImaginary;

                        var nextReal = factorReal * stepReal - factorImaginary * stepImaginary;
                        factorImaginary = factorReal * stepImaginary + factorImaginary * stepReal;
                        factorReal = nextReal;
                    }
                }
            }
        }

        private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded)
                RenderTimer_Tick(this, EventArgs.Empty);
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            _renderTimer.Stop();
            if (_capture != null)
            {
                _capture.DataAvailable -= Capture_DataAvailable;
                _capture.RecordingStopped -= Capture_RecordingStopped;
                try
                {
                    if (_captureStarted)
                        _capture.StopRecording();
                }
                catch { }
                _capture.Dispose();
                _capture = null;
                _captureStarted = false;
            }
        }
    }
}