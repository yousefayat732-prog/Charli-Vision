using System;
using System.Windows.Media.Imaging;

namespace CharliVision;

public sealed record TrackState(string Title, string Artist, string Album, bool Playing, BitmapSource? Cover, TimeSpan? Duration);
