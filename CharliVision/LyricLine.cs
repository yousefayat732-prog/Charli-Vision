using System;
using System.Collections.Generic;

namespace CharliVision;

public sealed record LyricLine(TimeSpan Time, string Text, IReadOnlyList<LyricWord>? Words = null);
