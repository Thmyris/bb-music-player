using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace BBMusicPlayer
{
    /// <summary>
    /// Leak-free WinMM waveOut + ffmpeg PCM audio engine with in-process ReplayGain 2.0 DSP,
    /// live volume control, Windows Job Object child-process lifetime guarantee, and
    /// lock-free FFT spectrum sample ring buffer.
    /// </summary>
    public sealed class AudioEngine : IDisposable
    {
        private const int SampleRate = 48000;
        private const int Channels = 2;
        private const int BitsPerSample = 16;
        private const int BlockAlign = Channels * (BitsPerSample / 8);
        private const int BufferCount = 6;
        private const int BufferBytes = 8192; // ~42.7 ms per buffer, ~256 ms ring
        public const int FftSize = 4096;

        private readonly object _sync = new object();
        private readonly IntPtr _jobHandle;
        private readonly float[] _fftRing = new float[FftSize];
        private int _fftRingPos;
        private readonly double[] _fftReal = new double[FftSize];
        private readonly double[] _fftImag = new double[FftSize];
        private readonly double[] _fftMag = new double[FftSize / 2];
        private readonly double[] _hannWindow = new double[FftSize];

        private Thread _workerThread;
        private volatile bool _stopRequested;
        private volatile bool _isPaused;
        private volatile bool _isPlaying;
        private volatile bool _disposed;
        private int _sessionId;

        private volatile float _volumeLinear = 0.72f;
        private volatile float _rgMultiplier = 1.0f;
        private volatile bool _hwVolumeActive;
        private float _lastSwGain = 0.72f;

        // Wait-free latest-value-wins volume writer so rapid slider drags never block the UI thread
        // on synchronous WinMM/audiosrv RPCs while keeping waveOut hardware volume latency ~0 ms.
        private readonly object _hwVolLock = new object();
        private readonly AutoResetEvent _hwVolEvent = new AutoResetEvent(false);
        private long _pendingHwVolume = -1L;
        private long _lastSentHwVolume = -1L;
        private Thread _hwVolThread;
        private volatile Func<uint, int> _hwVolumeSink;

        private long _positionBaseMs;
        private long _playedBytes;
        private IntPtr _hWaveOut = IntPtr.Zero;
        private Process _ffmpegProc;

        public event Action TrackEnded;

        public bool IsPlaying { get { return _isPlaying && !_isPaused; } }
        public bool IsPaused { get { return _isPlaying && _isPaused; } }
        public bool IsActive { get { return _isPlaying; } }

        public long PositionMs
        {
            get
            {
                long bytes = Interlocked.Read(ref _playedBytes);
                long deltaMs = (bytes * 1000L) / (SampleRate * BlockAlign);
                return Math.Max(0L, Interlocked.Read(ref _positionBaseMs) + deltaMs);
            }
        }

        public AudioEngine()
        {
            for (int i = 0; i < FftSize; i++)
            {
                _hannWindow[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
            }
            _jobHandle = CreateKillOnCloseJob();
        }

        public void SetVolume(float sliderVolume)
        {
            _volumeLinear = ReplayGainCalculator.PerceptualVolume(sliderVolume);
            QueueHwVolume(PackWaveVolume(_volumeLinear));
        }

        public void SetVolumeAndGain(float sliderVolume, float replayGainMultiplier)
        {
            _volumeLinear = ReplayGainCalculator.PerceptualVolume(sliderVolume);
            _rgMultiplier = Math.Max(0f, Math.Min(8f, replayGainMultiplier));
            QueueHwVolume(PackWaveVolume(_volumeLinear));
        }

        private void QueueHwVolume(uint packed)
        {
            if (_disposed) return;
            if (_hWaveOut == IntPtr.Zero && _hwVolumeSink == null) return;
            Interlocked.Exchange(ref _pendingHwVolume, (long)packed);
            EnsureVolumeWorker();
            try { _hwVolEvent.Set(); } catch { }
        }

        private void EnsureVolumeWorker()
        {
            if (_hwVolThread != null) return;
            lock (_hwVolLock)
            {
                if (_hwVolThread != null || _disposed) return;
                _hwVolThread = new Thread(VolumeWorkerLoop)
                {
                    IsBackground = true,
                    Name = "BBMusicVolume",
                    Priority = ThreadPriority.AboveNormal,
                };
                _hwVolThread.Start();
            }
        }

        private void VolumeWorkerLoop()
        {
            while (!_disposed)
            {
                try { _hwVolEvent.WaitOne(); }
                catch { break; }
                if (_disposed) break;

                while (!_disposed)
                {
                    long pending = Interlocked.Exchange(ref _pendingHwVolume, -1L);
                    if (pending < 0) break;
                    if (pending == Volatile.Read(ref _lastSentHwVolume)) continue;

                    var sink = _hwVolumeSink;
                    if (sink != null)
                    {
                        int rc = sink((uint)pending);
                        if (rc == 0) Volatile.Write(ref _lastSentHwVolume, pending);
                        continue;
                    }

                    lock (_hwVolLock)
                    {
                        if (_hWaveOut == IntPtr.Zero) break;
                        int rc = waveOutSetVolume(_hWaveOut, (uint)pending);
                        _hwVolumeActive = (rc == 0);
                        if (rc == 0) Volatile.Write(ref _lastSentHwVolume, pending);
                    }
                }
            }
        }

        /// <summary>Installs a test sink for the async coalescing volume dispatcher (no audio device opened).</summary>
        public void SetVolumeSinkForTest(Func<uint, int> sink)
        {
            _hwVolumeSink = sink;
            Volatile.Write(ref _lastSentHwVolume, -1L);
            Interlocked.Exchange(ref _pendingHwVolume, -1L);
        }

        private static uint PackWaveVolume(float linear)
        {
            int v = (int)Math.Round(Math.Max(0f, Math.Min(1f, linear)) * 65535f);
            uint u = (uint)(v & 0xFFFF);
            return u | (u << 16);
        }

        public void Play(string filePath, long startPositionMs = 0)
        {
            if (_disposed) return;
            Stop();

            string ffmpeg = AudioTagReader.FindFfmpeg();
            if (string.IsNullOrEmpty(ffmpeg))
                throw new InvalidOperationException("ffmpeg.exe was not found on PATH.");
            if (!File.Exists(filePath))
                throw new FileNotFoundException("Audio file not found.", filePath);

            int sid = Interlocked.Increment(ref _sessionId);
            _stopRequested = false;
            _isPaused = false;
            _isPlaying = true;
            Interlocked.Exchange(ref _positionBaseMs, Math.Max(0L, startPositionMs));
            Interlocked.Exchange(ref _playedBytes, 0L);
            Array.Clear(_fftRing, 0, _fftRing.Length);

            _workerThread = new Thread(() => PlaybackLoop(sid, ffmpeg, filePath, startPositionMs))
            {
                IsBackground = true,
                Name = "BBMusicAudioWorker",
                Priority = ThreadPriority.AboveNormal,
            };
            _workerThread.Start();
        }

        public void Pause()
        {
            lock (_sync)
            {
                if (!_isPlaying || _isPaused || _hWaveOut == IntPtr.Zero) return;
                _isPaused = true;
                waveOutPause(_hWaveOut);
            }
        }

        public void Resume()
        {
            lock (_sync)
            {
                if (!_isPlaying || !_isPaused || _hWaveOut == IntPtr.Zero) return;
                _isPaused = false;
                waveOutRestart(_hWaveOut);
            }
        }

        public void Stop()
        {
            Interlocked.Increment(ref _sessionId);
            _stopRequested = true;
            _isPaused = false;
            _isPlaying = false;

            lock (_sync)
            {
                KillFfmpegLocked();
                if (_hWaveOut != IntPtr.Zero)
                {
                    try { waveOutReset(_hWaveOut); } catch { }
                }
            }

            var worker = _workerThread;
            if (worker != null && worker != Thread.CurrentThread)
            {
                worker.Join(1500);
            }
            _workerThread = null;
            Array.Clear(_fftRing, 0, _fftRing.Length);
        }

        /// <summary>
        /// Computes normalized dB spectrum magnitudes [0..1] (representing -60 dB to 0 dB) into targetBins.
        /// Uses a 4096-point Hann-windowed FFT with log-frequency linear interpolation at low frequencies
        /// so adjacent bars move independently instead of repeating identical integer bins.
        /// Zero allocations per call.
        /// </summary>
        public void ComputeSpectrum(float[] targetBins)
        {
            if (targetBins == null || targetBins.Length == 0) return;
            if (!_isPlaying || _isPaused)
            {
                Array.Clear(targetBins, 0, targetBins.Length);
                return;
            }

            int pos = Volatile.Read(ref _fftRingPos);
            for (int i = 0; i < FftSize; i++)
            {
                int idx = (pos + i) & (FftSize - 1);
                _fftReal[i] = _fftRing[idx] * _hannWindow[i];
                _fftImag[i] = 0.0;
            }

            ComputeSpectrumFromWindowedBuffer(_fftReal, _fftImag, _fftMag, targetBins);
        }

        /// <summary>
        /// Pure FFT-to-bars mapper exposed for unit testing. Expects samples length == FftSize.
        /// </summary>
        public static void ComputeSpectrumFromSamples(float[] samples, float[] targetBins)
        {
            if (samples == null || targetBins == null || targetBins.Length == 0) return;
            var re = new double[FftSize];
            var im = new double[FftSize];
            var mag = new double[FftSize / 2];
            int count = Math.Min(samples.Length, FftSize);
            for (int i = 0; i < count; i++)
            {
                double w = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
                re[i] = samples[i] * w;
            }
            ComputeSpectrumFromWindowedBuffer(re, im, mag, targetBins);
        }

        private static void ComputeSpectrumFromWindowedBuffer(double[] re, double[] im, double[] mag, float[] targetBins)
        {
            FftInPlace(re, im);

            int half = FftSize / 2;
            const double normScale = 1.0 / (FftSize * 0.25);
            for (int k = 0; k < half; k++)
            {
                double r = re[k];
                double m = im[k];
                mag[k] = Math.Sqrt(r * r + m * m) * normScale;
            }

            int bins = targetBins.Length;
            // Log-spaced frequency mapping from ~30 Hz to ~18 kHz at 48 kHz sample rate (11.72 Hz/bin)
            double minBin = 30.0 * FftSize / SampleRate;
            double maxBin = Math.Min(half - 2.0, 18000.0 * FftSize / SampleRate);
            double logRatio = Math.Log(maxBin / minBin);

            for (int b = 0; b < bins; b++)
            {
                double f0 = minBin * Math.Exp(logRatio * b / bins);
                double f1 = minBin * Math.Exp(logRatio * (b + 1) / bins);
                double span = f1 - f0;

                double value;
                if (span < 1.5)
                {
                    // Interpolate smoothly between adjacent FFT bins so low-frequency bars never step identically.
                    double center = (f0 + f1) * 0.5;
                    int k0 = (int)Math.Floor(center);
                    if (k0 < 1) k0 = 1;
                    if (k0 >= half - 1) k0 = half - 2;
                    double frac = center - k0;
                    if (frac < 0.0) frac = 0.0;
                    if (frac > 1.0) frac = 1.0;
                    value = mag[k0] * (1.0 - frac) + mag[k0 + 1] * frac;
                }
                else
                {
                    int start = Math.Max(1, (int)Math.Floor(f0));
                    int end = Math.Min(half - 1, (int)Math.Ceiling(f1));
                    double maxMag = 0.0;
                    double sumSq = 0.0;
                    int n = 0;
                    for (int k = start; k <= end; k++)
                    {
                        double mk = mag[k];
                        if (mk > maxMag) maxMag = mk;
                        sumSq += mk * mk;
                        n++;
                    }
                    double rms = n > 0 ? Math.Sqrt(sumSq / n) : 0.0;
                    // Blend peak and RMS for punchy transients without wide flat shelves
                    value = maxMag * 0.65 + rms * 0.35;
                }

                double db = value > 1e-6 ? 20.0 * Math.Log10(value) : -60.0;
                float norm = (float)((db + 60.0) / 60.0);
                if (norm < 0f) norm = 0f;
                if (norm > 1f) norm = 1f;
                targetBins[b] = norm;
            }
        }

        private void PlaybackLoop(int sid, string ffmpeg, string filePath, long startPositionMs)
        {
            IntPtr hWave = IntPtr.Zero;
            var buffers = new byte[BufferCount][];
            var bufHandles = new GCHandle[BufferCount];
            var hdrHandles = new GCHandle[BufferCount];
            var headers = new WAVEHDR[BufferCount];
            var prepared = new bool[BufferCount];
            bool completedNaturally = false;

            try
            {
                var fmt = new WAVEFORMATEX
                {
                    wFormatTag = 1, // WAVE_FORMAT_PCM
                    nChannels = Channels,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = BitsPerSample,
                    nBlockAlign = BlockAlign,
                    nAvgBytesPerSec = SampleRate * BlockAlign,
                    cbSize = 0,
                };

                int openRes = waveOutOpen(out hWave, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
                if (openRes != 0)
                {
                    _isPlaying = false;
                    return;
                }

                lock (_sync)
                {
                    if (_stopRequested || sid != _sessionId) return;
                    lock (_hwVolLock)
                    {
                        _hWaveOut = hWave;
                        Interlocked.Exchange(ref _pendingHwVolume, -1L);
                        uint packed = PackWaveVolume(_volumeLinear);
                        int rc = waveOutSetVolume(hWave, packed);
                        _hwVolumeActive = (rc == 0);
                        Volatile.Write(ref _lastSentHwVolume, _hwVolumeActive ? (long)packed : -1L);
                        _lastSwGain = _hwVolumeActive ? _rgMultiplier : (_volumeLinear * _rgMultiplier);
                    }
                }

                for (int i = 0; i < BufferCount; i++)
                {
                    buffers[i] = new byte[BufferBytes];
                    bufHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                    headers[i] = new WAVEHDR
                    {
                        lpData = bufHandles[i].AddrOfPinnedObject(),
                        dwBufferLength = (uint)BufferBytes,
                    };
                    hdrHandles[i] = GCHandle.Alloc(headers[i], GCHandleType.Pinned);
                }

                string ssArg = startPositionMs > 0
                    ? "-ss " + (startPositionMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + " "
                    : "";

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = "-nostdin -hide_banner -loglevel error " + ssArg +
                                "-i \"" + filePath + "\" -f s16le -acodec pcm_s16le -ar " + SampleRate + " -ac " + Channels + " pipe:1",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };

                var proc = Process.Start(psi);
                if (proc == null) return;
                AssignProcessToJob(proc);

                lock (_sync)
                {
                    if (_stopRequested || sid != _sessionId)
                    {
                        try { proc.Kill(); } catch { }
                        proc.Dispose();
                        return;
                    }
                    _ffmpegProc = proc;
                }

                // Drain stderr asynchronously so ffmpeg never blocks on stderr pipe
                proc.BeginErrorReadLine();
                Stream stdout = proc.StandardOutput.BaseStream;

                int nextIdx = 0;
                while (!_stopRequested && sid == _sessionId)
                {
                    while (_isPaused && !_stopRequested && sid == _sessionId)
                    {
                        Thread.Sleep(20);
                    }
                    if (_stopRequested || sid != _sessionId) break;

                    // Wait until buffer slot is free
                    IntPtr hdrPtr = hdrHandles[nextIdx].AddrOfPinnedObject();
                    while (prepared[nextIdx] && (Marshal.ReadInt32(hdrPtr, 24) & WHDR_DONE) == 0)
                    {
                        if (_stopRequested || sid != _sessionId) break;
                        Thread.Sleep(5);
                    }
                    if (_stopRequested || sid != _sessionId) break;

                    if (prepared[nextIdx])
                    {
                        waveOutUnprepareHeader(hWave, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                        prepared[nextIdx] = false;
                    }

                    byte[] buf = buffers[nextIdx];
                    int totalRead = 0;
                    while (totalRead < BufferBytes && !_stopRequested && sid == _sessionId)
                    {
                        int n = stdout.Read(buf, totalRead, BufferBytes - totalRead);
                        if (n <= 0) break;
                        totalRead += n;
                    }

                    // Align to frame boundary
                    totalRead -= (totalRead % BlockAlign);
                    if (totalRead <= 0)
                    {
                        completedNaturally = !_stopRequested && sid == _sessionId;
                        break;
                    }

                    ApplyGainAndFeedFft(buf, totalRead);
                    Interlocked.Add(ref _playedBytes, totalRead);

                    // Update WAVEHDR length & flags in pinned struct
                    Marshal.WriteInt32(hdrPtr, 8, totalRead); // dwBufferLength (offset 8 on x64: IntPtr lpData is 8 bytes)
                    Marshal.WriteInt32(hdrPtr, 24, 0);        // dwFlags (offset 24 on x64)

                    if (waveOutPrepareHeader(hWave, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR))) == 0)
                    {
                        prepared[nextIdx] = true;
                        waveOutWrite(hWave, hdrPtr, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                    }

                    nextIdx = (nextIdx + 1) % BufferCount;
                }

                // If track ended naturally, wait for remaining queued buffers to finish playing
                if (completedNaturally)
                {
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (!prepared[i]) continue;
                        IntPtr hdrPtr = hdrHandles[i].AddrOfPinnedObject();
                        while ((Marshal.ReadInt32(hdrPtr, 24) & WHDR_DONE) == 0 && !_stopRequested && sid == _sessionId)
                        {
                            Thread.Sleep(10);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                lock (_sync)
                {
                    KillFfmpegLocked();
                    if (hWave != IntPtr.Zero)
                    {
                        try { waveOutReset(hWave); } catch { }
                    }
                    if (_hWaveOut == hWave)
                    {
                        lock (_hwVolLock)
                        {
                            if (_hWaveOut == hWave)
                            {
                                _hWaveOut = IntPtr.Zero;
                                _hwVolumeActive = false;
                                Volatile.Write(ref _lastSentHwVolume, -1L);
                                Interlocked.Exchange(ref _pendingHwVolume, -1L);
                            }
                        }
                    }
                }

                if (hWave != IntPtr.Zero)
                {
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (prepared[i] && hdrHandles[i].IsAllocated)
                        {
                            try { waveOutUnprepareHeader(hWave, hdrHandles[i].AddrOfPinnedObject(), (uint)Marshal.SizeOf(typeof(WAVEHDR))); } catch { }
                        }
                    }
                    try { waveOutClose(hWave); } catch { }
                }

                for (int i = 0; i < BufferCount; i++)
                {
                    if (hdrHandles[i].IsAllocated) hdrHandles[i].Free();
                    if (bufHandles[i].IsAllocated) bufHandles[i].Free();
                }

                if (sid == _sessionId)
                {
                    _isPlaying = false;
                    _isPaused = false;
                }

                if (completedNaturally && !_stopRequested && sid == _sessionId)
                {
                    var handler = TrackEnded;
                    if (handler != null) handler();
                }
            }
        }

        /// <summary>
        /// Linearly ramps 16-bit stereo PCM gain over up to 256 frames (~5.3 ms @ 48 kHz)
        /// so software fallback volume changes never click or zipper.
        /// </summary>
        public static float ApplyPcmGainRamp(byte[] buf, int byteCount, float startGain, float endGain)
        {
            int frames = byteCount / 4;
            int rampFrames = Math.Min(frames, 256);
            bool ramping = rampFrames > 0 && Math.Abs(endGain - startGain) > 0.0005f;
            float invRamp = ramping ? (1f / rampFrames) : 0f;
            int i = 0;
            for (int f = 0; f < frames; f++)
            {
                float g = (ramping && f < rampFrames) ? (startGain + (endGain - startGain) * ((f + 1) * invRamp)) : endGain;
                short sL = (short)(buf[i] | (buf[i + 1] << 8));
                short sR = (short)(buf[i + 2] | (buf[i + 3] << 8));
                float fL = sL * g;
                float fR = sR * g;
                int oL = fL > 32767f ? 32767 : (fL < -32768f ? -32768 : (int)fL);
                int oR = fR > 32767f ? 32767 : (fR < -32768f ? -32768 : (int)fR);
                buf[i] = (byte)(oL & 0xFF);
                buf[i + 1] = (byte)((oL >> 8) & 0xFF);
                buf[i + 2] = (byte)(oR & 0xFF);
                buf[i + 3] = (byte)((oR >> 8) & 0xFF);
                i += 4;
            }
            return endGain;
        }

        private void ApplyGainAndFeedFft(byte[] buf, int byteCount)
        {
            // When waveOutSetVolume is active, volume applies directly on the waveOut stream;
            // only apply ReplayGain in PCM so we never double-attenuate.
            float rg = _rgMultiplier;
            float targetGain = _hwVolumeActive ? rg : (_volumeLinear * rg);
            float startGain = _lastSwGain;
            int ringPos = _fftRingPos;
            int frames = byteCount / 4;
            int rampFrames = Math.Min(frames, 256);
            bool ramping = rampFrames > 0 && Math.Abs(targetGain - startGain) > 0.0005f;
            float invRamp = ramping ? (1f / rampFrames) : 0f;
            int i = 0;
            for (int f = 0; f < frames; f++)
            {
                float gain = (ramping && f < rampFrames) ? (startGain + (targetGain - startGain) * ((f + 1) * invRamp)) : targetGain;
                short sL = (short)(buf[i] | (buf[i + 1] << 8));
                short sR = (short)(buf[i + 2] | (buf[i + 3] << 8));

                float fL = sL * gain;
                float fR = sR * gain;

                // Soft clamp to 16-bit signed range
                int oL = fL > 32767f ? 32767 : (fL < -32768f ? -32768 : (int)fL);
                int oR = fR > 32767f ? 32767 : (fR < -32768f ? -32768 : (int)fR);

                buf[i] = (byte)(oL & 0xFF);
                buf[i + 1] = (byte)((oL >> 8) & 0xFF);
                buf[i + 2] = (byte)(oR & 0xFF);
                buf[i + 3] = (byte)((oR >> 8) & 0xFF);

                // Feed post-RG (pre-volume so spectrum stays lively at low volume) mono mix into FFT ring
                float mono = ((sL + sR) * 0.5f * rg) / 32768f;
                _fftRing[ringPos] = mono;
                ringPos = (ringPos + 1) & (FftSize - 1);

                i += 4;
            }
            _lastSwGain = targetGain;
            Volatile.Write(ref _fftRingPos, ringPos);
        }

        private static void FftInPlace(double[] re, double[] im)
        {
            int n = re.Length;
            int j = 0;
            for (int i = 1; i < n; i++)
            {
                int bit = n >> 1;
                while ((j & bit) != 0)
                {
                    j ^= bit;
                    bit >>= 1;
                }
                j ^= bit;
                if (i < j)
                {
                    double tr = re[i]; re[i] = re[j]; re[j] = tr;
                    double ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
            }

            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2.0 * Math.PI / len;
                double wLenRe = Math.Cos(ang);
                double wLenIm = Math.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < n; i += len)
                {
                    double wRe = 1.0, wIm = 0.0;
                    for (int k = 0; k < half; k++)
                    {
                        double uRe = re[i + k];
                        double uIm = im[i + k];
                        double vRe = re[i + k + half] * wRe - im[i + k + half] * wIm;
                        double vIm = re[i + k + half] * wIm + im[i + k + half] * wRe;

                        re[i + k] = uRe + vRe;
                        im[i + k] = uIm + vIm;
                        re[i + k + half] = uRe - vRe;
                        im[i + k + half] = uIm - vIm;

                        double nextRe = wRe * wLenRe - wIm * wLenIm;
                        wIm = wRe * wLenIm + wIm * wLenRe;
                        wRe = nextRe;
                    }
                }
            }
        }

        private void KillFfmpegLocked()
        {
            if (_ffmpegProc != null)
            {
                try
                {
                    if (!_ffmpegProc.HasExited) _ffmpegProc.Kill();
                }
                catch { }
                try { _ffmpegProc.Dispose(); } catch { }
                _ffmpegProc = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            try { _hwVolEvent.Set(); } catch { }
            var volThread = _hwVolThread;
            bool volExited = volThread == null || volThread == Thread.CurrentThread || volThread.Join(500);
            _hwVolThread = null;
            if (volExited) _hwVolEvent.Dispose();
            if (_jobHandle != IntPtr.Zero)
            {
                CloseHandle(_jobHandle);
            }
        }

        // --- WinMM P/Invoke ---
        private const int WHDR_DONE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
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
        private struct WAVEHDR
        {
            public IntPtr lpData;         // offset 0 (8 bytes on x64)
            public uint dwBufferLength;   // offset 8
            public uint dwBytesRecorded;  // offset 12
            public IntPtr dwUser;         // offset 16 (8 bytes on x64)
            public uint dwFlags;          // offset 24
            public uint dwLoops;          // offset 28
            public IntPtr lpNext;         // offset 32
            public IntPtr reserved;       // offset 40
        }

        [DllImport("winmm.dll")]
        private static extern int waveOutOpen(out IntPtr hWaveOut, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint dwFlags);

        [DllImport("winmm.dll")]
        private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

        [DllImport("winmm.dll")]
        private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

        [DllImport("winmm.dll")]
        private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

        [DllImport("winmm.dll")]
        private static extern int waveOutPause(IntPtr hWaveOut);

        [DllImport("winmm.dll")]
        private static extern int waveOutRestart(IntPtr hWaveOut);

        [DllImport("winmm.dll")]
        private static extern int waveOutReset(IntPtr hWaveOut);

        [DllImport("winmm.dll")]
        private static extern int waveOutClose(IntPtr hWaveOut);

        [DllImport("winmm.dll")]
        private static extern int waveOutSetVolume(IntPtr hWaveOut, uint dwVolume);

        // --- Windows Job Object (guarantees zero orphan ffmpeg processes) ---
        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private static IntPtr CreateKillOnCloseJob()
        {
            try
            {
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) return IntPtr.Zero;
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                SetInformationJobObject(job, 9, ref info, (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)));
                return job;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private void AssignProcessToJob(Process proc)
        {
            if (_jobHandle == IntPtr.Zero || proc == null) return;
            try { AssignProcessToJobObject(_jobHandle, proc.Handle); } catch { }
        }
    }
}
