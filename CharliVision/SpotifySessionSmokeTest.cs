using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace CharliVision;

public static class SpotifySessionSmokeTest
{
	public static bool Run(bool resume = false, bool skipAndRestore = false)
	{
		List<string> rows = new List<string>
		{
			"CHARLI VISION — SPOTIFY MEDIA SESSION LIVE",
			DateTimeOffset.Now.ToString("u")
		};
		bool flag = false;
		try
		{
			flag = Task.Run(async () =>
			{
				GlobalSystemMediaTransportControlsSession session = (await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetSessions().FirstOrDefault((GlobalSystemMediaTransportControlsSession x) => x.SourceAppUserModelId.Contains("spotify", StringComparison.OrdinalIgnoreCase));
				if ((object)session == null)
				{
					rows.Add("BLOCKED: No Spotify media session");
					return false;
				}
				GlobalSystemMediaTransportControlsSessionMediaProperties globalSystemMediaTransportControlsSessionMediaProperties = await session.TryGetMediaPropertiesAsync();
				string before = globalSystemMediaTransportControlsSessionMediaProperties?.Title ?? "";
				string text = globalSystemMediaTransportControlsSessionMediaProperties?.Artist ?? "";
				GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo = session.GetPlaybackInfo();
				bool playing = (object)playbackInfo != null && playbackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
				rows.Add("TITLE=" + before);
				rows.Add("ARTIST=" + text);
				rows.Add("BEFORE_PLAYING=" + playing);
				if (resume && !playing)
				{
					bool command = await session.TryPlayAsync();
					await Task.Delay(1200);
					GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo2 = session.GetPlaybackInfo();
					playing = (object)playbackInfo2 != null && playbackInfo2.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
					rows.Add("RESUME_ACCEPTED=" + command);
					rows.Add("AFTER_PLAYING=" + playing);
				}
				if (skipAndRestore)
				{
					bool command = await session.TrySkipNextAsync();
					await Task.Delay(1800);
					GlobalSystemMediaTransportControlsSessionMediaProperties globalSystemMediaTransportControlsSessionMediaProperties2 = await session.TryGetMediaPropertiesAsync();
					rows.Add("NEXT_ACCEPTED=" + command);
					rows.Add("NEXT_TITLE=" + globalSystemMediaTransportControlsSessionMediaProperties2?.Title);
					if (command && globalSystemMediaTransportControlsSessionMediaProperties2?.Title != before)
					{
						bool previous = await session.TrySkipPreviousAsync();
						await Task.Delay(1500);
						rows.Add("RESTORE_ACCEPTED=" + previous);
						GlobalSystemMediaTransportControlsSessionMediaProperties globalSystemMediaTransportControlsSessionMediaProperties3 = await session.TryGetMediaPropertiesAsync();
						rows.Add("RESTORED_TITLE=" + globalSystemMediaTransportControlsSessionMediaProperties3?.Title);
					}
				}
				GlobalSystemMediaTransportControlsSessionMediaProperties latest = await session.TryGetMediaPropertiesAsync();
				GlobalSystemMediaTransportControlsSessionTimelineProperties clock = session.GetTimelineProperties();
				rows.Add("CLOCK_POSITION_MS=" + clock.Position.TotalMilliseconds.ToString("0"));
				rows.Add("TRACK_TITLE=" + latest?.Title);
				TimeSpan timeSpan = clock.EndTime - clock.StartTime;
				rows.Add("TRACK_DURATION_MS=" + timeSpan.TotalMilliseconds.ToString("0"));
				if ((object)latest != null && !string.IsNullOrWhiteSpace(latest.Title) && !string.IsNullOrWhiteSpace(latest.Artist))
				{
					try
					{
						using LyricsService lyrics = new LyricsService();
						using CancellationTokenSource deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25L));
						LyricResult lyricResult = await lyrics.GetAsync(latest.Title, latest.Artist, latest.AlbumTitle ?? "", (timeSpan > TimeSpan.Zero) ? new TimeSpan?(timeSpan) : ((TimeSpan?)null), deadline.Token);
						rows.Add("LYRICS_SOURCE=" + lyricResult.Source);
						rows.Add("LYRICS_QUALITY=" + lyricResult.Quality);
						rows.Add("LYRICS_LINES=" + lyricResult.Lines.Count);
						rows.Add("LYRICS_PLAIN_CHARS=" + (lyricResult.PlainText?.Length ?? 0));
						rows.Add("LYRICS_STATUS=" + lyricResult.Status);
					}
					catch (Exception ex2)
					{
						rows.Add("LYRICS_ERROR=" + ex2.GetType().Name);
					}
				}
				return playing && (object)latest != null && clock.EndTime > clock.StartTime;
			}).GetAwaiter().GetResult();
		}
		catch (Exception ex)
		{
			rows.Add("ERROR=" + ex.GetType().Name + ": " + ex.Message);
			SettingsStore.Log(ex);
		}
		rows.Add("RESULT=" + (flag ? "PASS" : "BLOCKED_OR_FAILED"));
		try
		{
			Directory.CreateDirectory(SettingsStore.DirectoryPath);
			File.WriteAllLines(Path.Combine(SettingsStore.DirectoryPath, "spotify-session-test.txt"), rows);
		}
		catch
		{
		}
		return flag;
	}
}
