namespace PixelDash;

/// <summary>Egy pillanat hangképe; minden érték 0..1.</summary>
public sealed record AudioLevels(float[] Bands, float Left, float Right)
{
    public static readonly AudioLevels Silent = new(new float[SpectrumAnalyzer.BandCount], 0, 0);
}

/// <summary>
/// Csatornaszintek és 16 sávos spektrum 48 kHz-es sztereó mintákból; I/O nélkül.
/// A kijelzés a zene hangerejéhez igazodik (lassan követő referenciaszint), így halk forrásnál is mozog.
/// </summary>
public sealed class SpectrumAnalyzer
{
    public const int BandCount = 16, SampleRate = 48000;

    const int FftSize = 2048;            // 43 ms, 23 Hz-es felbontás
    const int LevelSamples = 1024;       // 21 ms a csatornaszintekhez
    const double MinHz = 40, MaxHz = 16000;
    const double TiltDbPerOctave = 3;    // a zene energiája felfelé kb. ennyivel csökken
    const double BandRangeDb = 36;
    // a zene hangereje többnyire csak pár dB-t mozog a csúcs alatt: ez a görbe a sáv közepére húzza le,
    // így a végét csak a csúcsok érik el (1 = arányos az amplitúdóval, nagyobb = kevesebb LED ég átlagosan)
    const double LevelCurve = 2.5, LevelRangeDb = 25;
    const double BandFloorDb = -50, LevelFloorDb = -45; // ennél halkabb hangot nem erősítünk fel
    const double RefFallDbPerSec = 2;    // ennyivel követi lefelé a halkuló zenét
    const double FallPerSec = 2.2;       // a sávok esése (teljes magasság/mp)
    const double LevelFallPerSec = 3;    // a LED-sáv szintjeinek esése

    static readonly double[] Window = [.. Enumerable.Range(0, FftSize).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / FftSize))];
    static readonly int[] Edges = [.. Enumerable.Range(0, BandCount + 1)
        .Select(i => (int)Math.Round(MinHz * Math.Pow(MaxHz / MinHz, (double)i / BandCount) * FftSize / SampleRate))];

    readonly float[] _left = new float[FftSize], _right = new float[FftSize];
    readonly double[] _re = new double[FftSize], _im = new double[FftSize];
    readonly double[] _bands = new double[BandCount];
    int _pos;
    double _levelL, _levelR;
    double _bandRef = BandFloorDb, _levelRef = LevelFloorDb;

    public void Add(float left, float right)
    {
        _left[_pos] = left;
        _right[_pos] = right;
        _pos = (_pos + 1) % FftSize;
    }

    /// <summary>A legutóbbi minták kiértékelése; <paramref name="dt"/> az előző hívás óta eltelt idő (mp).</summary>
    public AudioLevels Analyze(double dt)
    {
        double sumL = 0, sumR = 0;
        for (int i = 1; i <= LevelSamples; i++)
        {
            int p = (_pos - i + FftSize) % FftSize;
            sumL += _left[p] * _left[p];
            sumR += _right[p] * _right[p];
        }
        double dbL = Db(sumL / LevelSamples), dbR = Db(sumR / LevelSamples);
        // közös referencia, hogy a két csatorna aránya megmaradjon
        _levelRef = Math.Max(Math.Max(dbL, dbR), Math.Max(LevelFloorDb, _levelRef - RefFallDbPerSec * dt));
        _levelL = Smooth(_levelL, LevelScale(dbL - _levelRef), dt, LevelFallPerSec);
        _levelR = Smooth(_levelR, LevelScale(dbR - _levelRef), dt, LevelFallPerSec);

        for (int i = 0; i < FftSize; i++)
        {
            int p = (_pos + i) % FftSize;
            _re[i] = (_left[p] + _right[p]) * 0.5 * Window[i];
            _im[i] = 0;
        }
        Fft(_re, _im);

        Span<double> db = stackalloc double[BandCount];
        double max = double.NegativeInfinity;
        for (int b = 0; b < BandCount; b++)
        {
            double power = 0;
            int to = Math.Max(Edges[b] + 1, Edges[b + 1]);
            for (int k = Edges[b]; k < to; k++) power = Math.Max(power, _re[k] * _re[k] + _im[k] * _im[k]);
            // a Hann-ablakos szinusz csúcsa FftSize/4; a dőlés középen (800 Hz) 0
            double octave = Math.Log2(MaxHz / MinHz) * ((b + 0.5) / BandCount - 0.5);
            db[b] = Db(power / (FftSize / 4.0 * (FftSize / 4.0))) + TiltDbPerOctave * octave;
            max = Math.Max(max, db[b]);
        }
        _bandRef = Math.Max(max, Math.Max(BandFloorDb, _bandRef - RefFallDbPerSec * dt));
        var bands = new float[BandCount];
        for (int b = 0; b < BandCount; b++)
        {
            _bands[b] = Smooth(_bands[b], 1 + (db[b] - _bandRef) / BandRangeDb, dt, FallPerSec);
            bands[b] = (float)_bands[b];
        }
        return new(bands, (float)_levelL, (float)_levelR);
    }

    /// <summary>Felfelé azonnal, lefelé egyenletesen.</summary>
    static double Smooth(double old, double now, double dt, double fallPerSec) =>
        Math.Clamp(Math.Max(now, old - fallPerSec * dt), 0, 1);

    /// <summary>A referenciaszinthez mért dB-ből 0..1; a tartomány alatt pontosan 0.</summary>
    static double LevelScale(double db) => db < -LevelRangeDb ? 0 : Math.Pow(10, db / 20 * LevelCurve);

    static double Db(double power) => 10 * Math.Log10(power + 1e-12);

    /// <summary>Helyben számoló radix-2 FFT.</summary>
    static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (re[i], re[j], im[i], im[j]) = (re[j], re[i], im[j], im[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double a = -2 * Math.PI / len, stepR = Math.Cos(a), stepI = Math.Sin(a);
            for (int i = 0; i < n; i += len)
            {
                double wr = 1, wi = 0;
                for (int k = i; k < i + len / 2; k++)
                {
                    int m = k + len / 2;
                    double xr = re[m] * wr - im[m] * wi, xi = re[m] * wi + im[m] * wr;
                    re[m] = re[k] - xr; im[m] = im[k] - xi;
                    re[k] += xr; im[k] += xi;
                    (wr, wi) = (wr * stepR - wi * stepI, wr * stepI + wi * stepR);
                }
            }
        }
    }
}
