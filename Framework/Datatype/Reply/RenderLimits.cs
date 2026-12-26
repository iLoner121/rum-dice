namespace RumDice.Framework;

public sealed record RenderLimits(int TemplateLength = 16384, int Depth = 16, int Nodes = 1024,
    int Calls = 64, int OutputLength = 32768, int Segments = 16, int TimeoutMs = 2000, int History = 256);
