using System;
using System.Collections.Generic;

namespace LightSouls.Account
{
    [Serializable]
    public class DailyGhostUploadRequestDto
    {
        public int score;
        public int durationMs;
        public string payloadBase64 = string.Empty;
    }

    [Serializable]
    public class DailyGhostEntryDto
    {
        public int rank;
        public int seed;
        public string displayName = string.Empty;
        public int score;
        public int durationMs;
        public string payloadBase64 = string.Empty;
        public int payloadBytes;
        public string createdAt = string.Empty;
        public string expiresAt = string.Empty;
    }

    [Serializable]
    public class DailyGhostUploadResponseDto
    {
        public bool accepted;
        public bool keptInTop;
        public int seed;
        public int rank;
        public int totalForSeed;
        public string expiresAt = string.Empty;
    }

    [Serializable]
    public class DailyGhostListResponseDto
    {
        public int seed;
        public List<DailyGhostEntryDto> ghosts = new List<DailyGhostEntryDto>();
        public int totalReturned;
    }

    [Serializable]
    public class GravestoneUploadRequestDto
    {
        public string epitaphCode = "ink_spent";
        public string causeCode = "enemy_swarm";
        public int floorDepth = 1;
        public int roomIndex;
        public float posX;
        public float posZ;
        public string dominantGlyph = "slash";
    }

    [Serializable]
    public class GravestoneEntryDto
    {
        public string gravestoneId = string.Empty;
        public string dungeonId = string.Empty;
        public string epitaphCode = string.Empty;
        public string causeCode = string.Empty;
        public int floorDepth;
        public int roomIndex;
        public float posX;
        public float posZ;
        public string dominantGlyph = string.Empty;
        public string createdAt = string.Empty;
    }

    [Serializable]
    public class GravestoneUploadResponseDto
    {
        public bool accepted;
        public GravestoneEntryDto gravestone;
    }

    [Serializable]
    public class GravestoneListResponseDto
    {
        public string dungeonId = string.Empty;
        public List<GravestoneEntryDto> gravestones = new List<GravestoneEntryDto>();
        public int totalReturned;
    }
}
