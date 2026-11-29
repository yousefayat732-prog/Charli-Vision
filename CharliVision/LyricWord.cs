using System;

namespace CharliVision;

public sealed record LyricWord(TimeSpan Start, TimeSpan? End, string Text);
