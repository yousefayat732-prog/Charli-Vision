using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using NAudio.CoreAudioApi;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace CharliVision;

public sealed class MediaController : IDisposable
{
	private GlobalSystemMediaTransportControlsSessionManager? _manager;

	private GlobalSystemMediaTransportControlsSession? _session;

	private string _trackKey = "";

	private BitmapSource? _cover;

	private bool _lastPlaying;

	private bool _hadSpotify;

	private TimeSpan? _lastReportedDuration;

	private volatile bool _needsDiscovery = true;

	private volatile bool _needsMetadata = true;

	private long _lastDiscovery;

	private long _lastMetadata;

	private long _lastRequested;

	private long _retryAfter;

	private bool _disposed;

	public PrecisionPlaybackClock Clock { get; } = new PrecisionPlaybackClock();

	public double LastMetadataQueryMs { get; private set; }

	public double LastPollMs { get; private set; }

	public double LastRecognitionDelayMs { get; private set; }

	public event Action<TrackState>? Changed;

	public event Action? RefreshRequested;

	internal static bool NeedsDurationRefresh(TimeSpan? reported, TimeSpan? current)
	{
		if (current.HasValue)
		{
			if (reported.HasValue)
			{
				return Math.Abs((current.Value - reported.Value).TotalSeconds) > 2.0;
			}
			return true;
		}
		return false;
	}

	private void ManagerChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs e)
	{
		_needsDiscovery = true;
		Notify();
	}

	private void MediaChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs e)
	{
		_needsMetadata = true;
		Notify();
	}

	private void TimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs e)
	{
		Notify();
	}

	private void PlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs e)
	{
		Notify();
	}

	private void Notify()
	{
		long timestamp = Stopwatch.GetTimestamp();
		long num = Interlocked.Read(in _lastRequested);
		if (!((double)(timestamp - num) / (double)Stopwatch.Frequency < 0.08))
		{
			Interlocked.Exchange(ref _lastRequested, timestamp);
			RefreshRequested?.Invoke();
		}
	}

	private void Unsubscribe()
	{
		if ((object)_session != null)
		{
			try
			{
				_session.MediaPropertiesChanged -= MediaChanged;
				_session.PlaybackInfoChanged -= PlaybackChanged;
				_session.TimelinePropertiesChanged -= TimelineChanged;
			}
			catch
			{
			}
		}
		_session = null;
	}

	private void SetSession(GlobalSystemMediaTransportControlsSession? session)
	{
		if ((object)_session != session)
		{
			Unsubscribe();
			_session = session;
			_needsMetadata = true;
			_trackKey = "";
			_lastReportedDuration = null;
			Clock.Reset();
			if ((object)session != null)
			{
				session.MediaPropertiesChanged += MediaChanged;
				session.PlaybackInfoChanged += PlaybackChanged;
				session.TimelinePropertiesChanged += TimelineChanged;
			}
		}
	}

	public async Task PollAsync()
	{
		if (_disposed || Stopwatch.GetTimestamp() < _retryAfter)
		{
			return;
		}
		long began = Stopwatch.GetTimestamp();
		try
		{
			if ((object)_manager == null)
			{
				_manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
				_manager.SessionsChanged += ManagerChanged;
				_needsDiscovery = true;
			}
			long timestamp = Stopwatch.GetTimestamp();
			if (_needsDiscovery || (double)(timestamp - _lastDiscovery) / (double)Stopwatch.Frequency > 2.5)
			{
				_lastDiscovery = timestamp;
				_needsDiscovery = false;
				GlobalSystemMediaTransportControlsSession globalSystemMediaTransportControlsSession = _manager.GetSessions().FirstOrDefault((GlobalSystemMediaTransportControlsSession s) => s.SourceAppUserModelId.Contains("spotify", StringComparison.OrdinalIgnoreCase));
				if ((object)_session == null || (object)globalSystemMediaTransportControlsSession == null || _session.SourceAppUserModelId != globalSystemMediaTransportControlsSession.SourceAppUserModelId)
				{
					SetSession(globalSystemMediaTransportControlsSession);
				}
			}
			if ((object)_session == null)
			{
				Clock.Reset();
				if (_hadSpotify)
				{
					_hadSpotify = false;
					_trackKey = "";
					_cover = null;
					Changed?.Invoke(new TrackState("CHARLI VISION", "SPOTIFY STARTEN", "", Playing: false, null, null));
				}
				return;
			}
			_hadSpotify = true;
			GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo = _session.GetPlaybackInfo();
			bool playing = (object)playbackInfo != null && playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
			double rate = playbackInfo?.PlaybackRate ?? 1.0;
			if (rate <= 0.0 || !double.IsFinite(rate))
			{
				rate = 1.0;
			}
			GlobalSystemMediaTransportControlsSessionTimelineProperties timelineProperties = _session.GetTimelineProperties();
			long capture = Stopwatch.GetTimestamp();
			DateTimeOffset observedUtc = DateTimeOffset.UtcNow;
			TimeSpan timeSpan = timelineProperties.EndTime - timelineProperties.StartTime;
			bool valid = timeSpan > TimeSpan.FromSeconds(2L) && timeSpan < TimeSpan.FromHours(3) && timelineProperties.Position >= TimeSpan.Zero && timelineProperties.Position <= timeSpan + TimeSpan.FromSeconds(5L) && timelineProperties.LastUpdatedTime.Year >= 2020;
			PlaybackClock sample = new PlaybackClock(timelineProperties.Position, timeSpan, timelineProperties.LastUpdatedTime, playing, valid);
			Clock.Update(sample, rate, capture, observedUtc);
			if (_needsMetadata || (double)(capture - _lastMetadata) / (double)Stopwatch.Frequency > 4.0)
			{
				_needsMetadata = false;
				_lastMetadata = capture;
				Stopwatch metaTimer = Stopwatch.StartNew();
				GlobalSystemMediaTransportControlsSessionMediaProperties globalSystemMediaTransportControlsSessionMediaProperties = await _session.TryGetMediaPropertiesAsync();
				LastMetadataQueryMs = metaTimer.Elapsed.TotalMilliseconds;
				if ((object)globalSystemMediaTransportControlsSessionMediaProperties != null)
				{
					string title = (string.IsNullOrWhiteSpace(globalSystemMediaTransportControlsSessionMediaProperties.Title) ? "CHARLI VISION" : globalSystemMediaTransportControlsSessionMediaProperties.Title.Trim());
					string artist = (string.IsNullOrWhiteSpace(globalSystemMediaTransportControlsSessionMediaProperties.Artist) ? "SPOTIFY" : globalSystemMediaTransportControlsSessionMediaProperties.Artist.Trim());
					string album = globalSystemMediaTransportControlsSessionMediaProperties.AlbumTitle ?? "";
					string text = title + "\n" + artist + "\n" + album;
					bool changed = text != _trackKey;
					if (changed)
					{
						_trackKey = text;
						_cover = await ReadCover(globalSystemMediaTransportControlsSessionMediaProperties.Thumbnail);
						Clock.Update(sample, rate, capture, observedUtc, newTrack: true);
						LastRecognitionDelayMs = (double)(Stopwatch.GetTimestamp() - began) * 1000.0 / (double)Stopwatch.Frequency;
					}
					TimeSpan? timeSpan2 = (Clock.Valid ? new TimeSpan?(Clock.Duration) : ((TimeSpan?)null));
					if (changed || playing != _lastPlaying || NeedsDurationRefresh(_lastReportedDuration, timeSpan2))
					{
						_lastPlaying = playing;
						_lastReportedDuration = timeSpan2;
						Changed?.Invoke(new TrackState(title, artist, album, playing, _cover, timeSpan2));
					}
				}
			}
			else if (playing != _lastPlaying || NeedsDurationRefresh(_lastReportedDuration, Clock.Valid ? new TimeSpan?(Clock.Duration) : ((TimeSpan?)null)))
			{
				_lastPlaying = playing;
				TimeSpan? duration = (_lastReportedDuration = (Clock.Valid ? new TimeSpan?(Clock.Duration) : ((TimeSpan?)null)));
				string[] source = _trackKey.Split('\n');
				Changed?.Invoke(new TrackState(source.ElementAtOrDefault(0) ?? "CHARLI VISION", source.ElementAtOrDefault(1) ?? "SPOTIFY", source.ElementAtOrDefault(2) ?? "", playing, _cover, duration));
			}
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			try
			{
				GlobalSystemMediaTransportControlsSessionManager? manager = _manager;
				if ((object)manager != null)
				{
					manager.SessionsChanged -= ManagerChanged;
				}
			}
			catch
			{
			}
			_manager = null;
			Unsubscribe();
			Clock.Reset();
			_retryAfter = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency;
			_needsDiscovery = true;
		}
		finally
		{
			LastPollMs = (double)(Stopwatch.GetTimestamp() - began) * 1000.0 / (double)Stopwatch.Frequency;
		}
	}

	private static async Task<BitmapSource?> ReadCover(IRandomAccessStreamReference? thumbnail)
	{
		if (thumbnail == null)
		{
			return null;
		}
		try
		{
			using IRandomAccessStreamWithContentType input = await thumbnail.OpenReadAsync();
			if (input.Size == 0L || input.Size > 8000000)
			{
				return null;
			}
			using DataReader reader = new DataReader(input);
			uint length = (uint)input.Size;
			await reader.LoadAsync(length);
			byte[] bytes = new byte[length];
			reader.ReadBytes(bytes);
			return await Task.Run((Func<BitmapSource>)(() =>
			{
				using MemoryStream streamSource = new MemoryStream(bytes, writable: false);
				BitmapImage bitmapImage = new BitmapImage();
				bitmapImage.BeginInit();
				bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
				bitmapImage.DecodePixelWidth = 640;
				bitmapImage.StreamSource = streamSource;
				bitmapImage.EndInit();
				bitmapImage.Freeze();
				return bitmapImage;
			})).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return null;
		}
	}

	public async Task Toggle()
	{
		if ((object)_session != null)
		{
			await _session.TryTogglePlayPauseAsync();
		}
	}

	public async Task Next()
	{
		if ((object)_session != null)
		{
			await _session.TrySkipNextAsync();
		}
	}

	public async Task Previous()
	{
		if ((object)_session != null)
		{
			await _session.TrySkipPreviousAsync();
		}
	}

	public bool ChangeSpotifyVolume(float delta, bool toggleMute = false)
	{
		try
		{
			using MMDeviceEnumerator mMDeviceEnumerator = new MMDeviceEnumerator();
			using MMDevice mMDevice = mMDeviceEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
			SessionCollection sessions = mMDevice.AudioSessionManager.Sessions;
			bool result = false;
			for (int i = 0; i < sessions.Count; i++)
			{
				AudioSessionControl audioSessionControl = sessions[i];
				try
				{
					using Process process = Process.GetProcessById((int)audioSessionControl.GetProcessID);
					if (process.ProcessName.Contains("spotify", StringComparison.OrdinalIgnoreCase))
					{
						if (toggleMute)
						{
							audioSessionControl.SimpleAudioVolume.Mute = !audioSessionControl.SimpleAudioVolume.Mute;
						}
						else
						{
							audioSessionControl.SimpleAudioVolume.Volume = Math.Clamp(audioSessionControl.SimpleAudioVolume.Volume + delta, 0f, 1f);
						}
						result = true;
					}
				}
				catch
				{
				}
			}
			return result;
		}
		catch (Exception exception)
		{
			SettingsStore.Log(exception);
			return false;
		}
	}

	public void Dispose()
	{
		_disposed = true;
		try
		{
			GlobalSystemMediaTransportControlsSessionManager? manager = _manager;
			if ((object)manager != null)
			{
				manager.SessionsChanged -= ManagerChanged;
			}
		}
		catch
		{
		}
		Unsubscribe();
		_manager = null;
	}
}
