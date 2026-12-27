namespace LightSouls.Combat.Audio
{
    public enum SoundCueId
    {
        SwordSlash = 0,
        RuneCastSuccess = 1,
        RuneCastFail = 2,
        ElementFire = 3,
        ElementIce = 4,
        ElementLightning = 5,
        ElementVoid = 6,
        Dash = 7,
        ImpactHit = 8,
        EnemyDefeated = 9,
        UiClick = 10,
        Victory = 11,
        Defeat = 12,
        MusicAmbient = 13,
        MusicCombat = 14
    }

    public readonly struct SoundCueSpec
    {
        public readonly int Priority;
        public readonly float CooldownSeconds;
        public readonly bool PitchJitter;
        public readonly bool IsMusic;

        public SoundCueSpec(int priority, float cooldownSeconds, bool pitchJitter, bool isMusic)
        {
            Priority = priority;
            CooldownSeconds = cooldownSeconds;
            PitchJitter = pitchJitter;
            IsMusic = isMusic;
        }
    }

    public static class SoundCueMetadata
    {
        public const int CueCount = 15;
        public const float MinSfxCooldownSeconds = 0.045f;

        public static SoundCueSpec GetSpec(SoundCueId cue)
        {
            switch (cue)
            {
                case SoundCueId.UiClick:
                case SoundCueId.RuneCastSuccess:
                case SoundCueId.Dash:
                case SoundCueId.Victory:
                case SoundCueId.Defeat:
                    return new SoundCueSpec(10, MinSfxCooldownSeconds, false, false);
                case SoundCueId.ElementFire:
                case SoundCueId.ElementIce:
                case SoundCueId.ElementLightning:
                case SoundCueId.ElementVoid:
                    return new SoundCueSpec(6, MinSfxCooldownSeconds, true, false);
                case SoundCueId.ImpactHit:
                case SoundCueId.SwordSlash:
                    return new SoundCueSpec(6, MinSfxCooldownSeconds, true, false);
                case SoundCueId.EnemyDefeated:
                    return new SoundCueSpec(5, MinSfxCooldownSeconds, true, false);
                case SoundCueId.RuneCastFail:
                    return new SoundCueSpec(4, 0.08f, false, false);
                case SoundCueId.MusicAmbient:
                case SoundCueId.MusicCombat:
                    return new SoundCueSpec(0, 0f, false, true);
                default:
                    return new SoundCueSpec(5, MinSfxCooldownSeconds, true, false);
            }
        }
    }
}
