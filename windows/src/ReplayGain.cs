using System;

namespace BBMusicPlayer
{
    public struct AppliedGain
    {
        public float LinearMultiplier;
        public float EffectiveGainDb;
        public string SourceLabel;
        public bool ClippingPrevented;
    }

    public static class ReplayGainCalculator
    {
        public static AppliedGain Compute(ReplayGainInfo info, ReplayGainSettings settings, bool isShuffle)
        {
            if (settings == null || settings.Mode == ReplayGainMode.Off)
            {
                return new AppliedGain
                {
                    LinearMultiplier = 1f,
                    EffectiveGainDb = 0f,
                    SourceLabel = "Off",
                    ClippingPrevented = false,
                };
            }

            float? chosenGain = null;
            float? chosenPeak = null;
            string label = "No RG";

            if (info != null && info.HasAnyGain)
            {
                ReplayGainMode effectiveMode = settings.Mode == ReplayGainMode.Auto
                    ? (isShuffle ? ReplayGainMode.Track : ReplayGainMode.Album)
                    : settings.Mode;

                if (effectiveMode == ReplayGainMode.Album)
                {
                    if (info.AlbumGainDb.HasValue)
                    {
                        chosenGain = info.AlbumGainDb.Value;
                        chosenPeak = info.AlbumPeak ?? info.TrackPeak;
                        label = "Album";
                    }
                    else if (info.TrackGainDb.HasValue)
                    {
                        chosenGain = info.TrackGainDb.Value;
                        chosenPeak = info.TrackPeak;
                        label = "Track";
                    }
                }
                else
                {
                    if (info.TrackGainDb.HasValue)
                    {
                        chosenGain = info.TrackGainDb.Value;
                        chosenPeak = info.TrackPeak;
                        label = "Track";
                    }
                    else if (info.AlbumGainDb.HasValue)
                    {
                        chosenGain = info.AlbumGainDb.Value;
                        chosenPeak = info.AlbumPeak;
                        label = "Album";
                    }
                }
            }

            float db = chosenGain.HasValue
                ? chosenGain.Value + settings.PreampWithRgDb
                : settings.PreampWithoutRgDb;

            float mult = (float)Math.Pow(10.0, db / 20.0);
            bool clipped = false;

            if (settings.PreventClipping && chosenPeak.HasValue && chosenPeak.Value > 0.0001f)
            {
                float maxMult = 1f / chosenPeak.Value;
                if (mult > maxMult)
                {
                    mult = maxMult;
                    db = (float)(20.0 * Math.Log10(mult));
                    clipped = true;
                }
            }

            if (mult < 0f || float.IsNaN(mult) || float.IsInfinity(mult)) mult = 1f;
            if (mult > 8f) mult = 8f;

            return new AppliedGain
            {
                LinearMultiplier = mult,
                EffectiveGainDb = db,
                SourceLabel = label,
                ClippingPrevented = clipped,
            };
        }

        public static float PerceptualVolume(float slider)
        {
            float clamped = Math.Max(0f, Math.Min(1f, slider));
            return clamped * clamped;
        }
    }
}
