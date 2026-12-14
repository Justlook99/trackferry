using TrackFerry.CoreBridge.Data;
using TrackFerry.CoreBridge.Models;
using Xunit;

namespace TrackFerry.Desktop.Tests;

public sealed class TrackFerryApiClientTests
{
    [Fact]
    public void FlowHistory_MergesRepeatedSnapshotsWithoutCollapsingSeparatePlays()
    {
        var history = new FlowHistory();
        var record = new CommandFlowRecord("live-8", "demo", "示例音箱", "示例歌", "", "takeover",
            "library", "示例歌", "示例歌手", "正在接管", 0, DateTimeOffset.UnixEpoch,
            [new FlowStageNode("live", "播放", "arrived", 0, "等待音箱")]);
        Assert.True(history.Merge(record));
        for (var tick = 0; tick < 100; tick++)
            Assert.False(history.Merge(record with { Stages = record.Stages.ToList() }));
        var confirmed = record with { Outcome = SourceNames.Outcome("confirmed", true), TotalMs = 523 };
        Assert.True(history.Merge(confirmed));
        Assert.False(history.Merge(record, historical: true));
        Assert.Equal("已确认播放", Assert.Single(history.Items).Outcome);
        Assert.True(history.Merge(record with { Id = "live-9", Timestamp = record.Timestamp.AddMinutes(1) }));
        Assert.Equal(new[] { "live-9", "live-8" }, history.Items.Select(item => item.Id));
        Assert.Equal("进行中", SourceNames.Outcome("unknown", false));
    }

    [Fact]
    public async Task MediaFolder_PersistsAndClearLeavesUnrelatedFilesAlone()
    {
        using var temp = new TemporaryFolder();
        var config = Path.Combine(temp.Path, "config");
        var destination = Path.Combine(temp.Path, "media");
        using (var repo = new CoreMusicRepository(config, "test", new NetworkRouteManager()))
        {
            repo.SetMediaFolder(destination);
            Assert.Equal(Path.Combine(destination, "TrackFerry", "stream-cache"), repo.StreamCacheDirectory);
            await File.WriteAllTextAsync(Path.Combine(repo.StreamCacheDirectory, "notes.txt"), "保留");
            await File.WriteAllBytesAsync(Path.Combine(repo.StreamCacheDirectory, new string('a', 24) + ".audio"), new byte[2048]);
        }
        using var restored = new CoreMusicRepository(config, "test", new NetworkRouteManager());
        Assert.Equal(Path.Combine(destination, "TrackFerry"), restored.MediaRoot);
        Assert.Equal(2048, (await restored.GetCachePoolStatusAsync()).UsedBytes);
        await restored.ClearCachePoolAsync();
        Assert.Equal(0, (await restored.GetCachePoolStatusAsync()).UsedBytes);
        Assert.True(File.Exists(Path.Combine(restored.StreamCacheDirectory, "notes.txt")));
        restored.SetMediaFolder(null);
        Assert.Equal(config, restored.MediaRoot);
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("tf-media-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [Fact]
    public async Task SpeakerTakeoverAndLiveFlow_ShouldEmitRealtimeRecord()
    {
        using var api = new SandboxTrackFerryApiClient();
        CommandFlowRecord? received = null;
        api.LiveFlowReceived += (_, r) => received = r;

        var speakers = await api.GetSpeakersAsync();
        Assert.NotEmpty(speakers);

        var modeRes = await api.UpdateSpeakerModeAsync(speakers[0].DeviceId, "observe");
        Assert.True(modeRes.Ok);

        var testRes = await api.TestSpeakerTakeoverAsync(speakers[0].DeviceId);
        Assert.True(testRes.Ok);
        Assert.NotNull(received);
        Assert.Equal(speakers[0].DeviceId, received!.DeviceId);
    }

    [Fact]
    public async Task AlarmsAndAiMode_ShouldSupportFullCrudAndDemoQuery()
    {
        using var api = new SandboxTrackFerryApiClient();
        var initialAlarms = await api.GetAlarmsAsync();
        var createRes = await api.CreateAlarmAsync("测试晨间唤醒", "spk-living", 8, 15, "cn_workday", "我的收藏", 42);
        Assert.True(createRes.Ok);

        var updatedAlarms = await api.GetAlarmsAsync();
        Assert.Equal(initialAlarms.Count + 1, updatedAlarms.Count);

        var aiAsk = await api.AskAiDemoAsync("无损音频值得听吗？", "客厅 Sound Pro");
        Assert.True(aiAsk.Ok);
        var history = await api.GetAiHistoryAsync();
        Assert.Contains(history, h => h.Question.Contains("无损音频"));
    }

    [Fact]
    public async Task TvCastMissingAndServerSettings_ShouldPersistChanges()
    {
        using var api = new SandboxTrackFerryApiClient();
        var pairRes = await api.PairTvByCodeAsync("884210", "书房电视");
        Assert.True(pairRes.Ok);
        var tvs = await api.GetTvDevicesAsync();
        Assert.Contains(tvs, t => t.Name == "书房电视");

        var missingBefore = await api.GetMissingTracksAsync();
        Assert.NotEmpty(missingBefore);
        var acqRes = await api.AcquireTrackToLibraryAsync(missingBefore[0].Title, missingBefore[0].Artist);
        Assert.True(acqRes.Ok);

        var saveRes = await api.SaveGeneralSettingsAsync("http://192.168.1.99:18561", 16, true, false);
        Assert.True(saveRes.Ok);
        var snap = await api.GetServerSettingsAsync();
        Assert.Equal("http://192.168.1.99:18561", snap.PublicBaseUrl);
        Assert.Equal(16, snap.CacheLimitGb);
        Assert.False(snap.HomeAssistantEnabled);
    }

    [Fact]
    public async Task HttpApiClient_ShouldMatchRealGoServerRoutesAndMethods()
    {
        var recorded = new List<(string Method, string Path, string Body)>();
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(cts.Token); }
                catch { break; }

                using (client)
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    var reqLine = await reader.ReadLineAsync();
                    if (string.IsNullOrWhiteSpace(reqLine)) continue;
                    var parts = reqLine.Split(' ');
                    var method = parts[0];
                    var path = parts[1];
                    int contentLen = 0;
                    string? line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(line["Content-Length:".Length..].Trim(), out contentLen);
                        }
                    }
                    var bodyChars = new char[contentLen];
                    if (contentLen > 0) await reader.ReadBlockAsync(bodyChars, 0, contentLen);
                    var body = new string(bodyChars);
                    lock (recorded) recorded.Add((method, path, body));

                    var respBody = (method, path) switch
                    {
                        ("GET", "/api/alarms") => "{\"alarms\":[{\"id\":7,\"name\":\"早起\",\"enabled\":false,\"device_id\":\"d1\",\"hour\":7,\"minute\":30,\"repeat_kind\":\"cn_workday\",\"weekdays_mask\":62}]}",
                        ("GET", "/api/session") => "{\"authenticated\":true,\"setup_required\":false,\"build\":{\"version\":\"v1.20.0\",\"commit\":\"abc1234\"}}",
                        ("GET", "/api/library/missing") => "{\"songs\":[{\"title\":\"青石巷\",\"artist\":\"林渡\",\"plays\":3,\"last_ms\":1700000000000,\"owned\":false}]}",
                        ("GET", "/api/ai-mode") => "{\"stream_ready\":true,\"config\":{\"enabled\":true,\"phrase\":\"问渡口\",\"identity\":\"助手\",\"prompt\":\"简洁\",\"wait_cue\":true,\"music_skill\":true,\"chat\":{\"kind\":\"chat\",\"url\":\"https://api.deepseek.com/v1\",\"model\":\"deepseek-chat\",\"has_key\":true},\"speech\":{\"kind\":\"xiaoai\",\"url\":\"\",\"model\":\"\",\"voice\":\"\",\"style\":\"\"},\"fallback\":\"xiaoai\",\"devices\":[{\"id\":\"d1\",\"continuous\":true}]}}",
                        ("POST", "/api/ai-mode/test") => "{\"text\":\"黑胶底噪源于机械摩擦。\",\"ms\":420}",
                        ("POST", "/api/home/token") => "{\"token\":\"real_server_ha_token_999\"}",
                        ("GET", "/api/tv/devices") => "{\"devices\":[{\"id\":\"tv1\",\"name\":\"客厅电视\",\"paired_at\":\"2026-12-10\"}]}",
                        ("GET", "/api/tv/outputs") => "{\"devices\":[{\"id\":\"tv1\",\"online\":true,\"playback\":{\"phase\":\"playing\",\"volume\":66,\"mode\":\"shuffle\",\"current\":{\"title\":\"夜渡潮声\",\"artist\":\"林渡\"}}}]}",
                        ("GET", "/api/client/v1/outputs") => "{\"tvs\":[{\"id\":\"tv1\",\"type\":\"tv\",\"kind\":\"tv\",\"name\":\"客厅电视\",\"online\":true,\"playing\":true,\"current_title\":\"夜渡潮声\",\"current_artist\":\"林渡\"},{\"id\":\"cast-1\",\"type\":\"tv\",\"kind\":\"dlna\",\"name\":\"客厅功放\",\"online\":true}]}",
                        ("GET", "/api/client/v1/outputs/tv1/snapshot") => "{\"playback\":{\"phase\":\"playing\",\"volume\":66,\"mode\":\"shuffle\",\"current\":{\"title\":\"夜渡潮声\",\"artist\":\"林渡\"}},\"items\":[]}",
                        ("GET", "/api/client/v1/outputs/tv-1/snapshot") => "{\"playback\":{\"phase\":\"playing\",\"position_ms\":12000,\"duration_ms\":180000,\"volume\":66,\"index\":0,\"revision\":\"rev-1\",\"entry\":\"entry-1\",\"current\":{\"title\":\"夜渡潮声\",\"artist\":\"林渡\"}},\"items\":[{\"id\":1,\"title\":\"夜渡潮声\",\"artist\":\"林渡\",\"duration_ms\":180000}]}",
                        ("POST", "/api/client/v1/outputs/tv-1/commands") => "{\"confirmed\":true}",
                        ("POST", "/api/tv/devices") => "{\"id\":\"tv2\",\"name\":\"Android TV\"}",
                        ("GET", var p) when p.StartsWith("/api/logs") => "{\"entries\":[{\"seq\":1,\"time\":\"12:00:00\",\"level\":\"info\",\"topic\":\"api\",\"message\":\"ok\"}]}",
                        ("GET", "/api/config/export") => "{\"version\":1,\"settings\":{}}",
                        ("POST", "/api/config/import?dry_run=1") => "{\"dry_run\":true,\"applied_settings\":5,\"applied_devices\":[\"d1\"],\"skipped_devices\":[],\"imported_alarms\":[],\"has_credentials\":false}",
                        ("GET", "/api/public-url") => "{\"url\":\"http://10.0.0.8:18561\",\"config\":\"http://10.0.0.8:18561\",\"ok\":true}",
                        ("GET", "/api/home") => "{\"enabled\":true,\"has_token\":true,\"connected\":2}",
                        ("GET", "/api/storage") => "{\"data\":{\"dir\":\"/data\"},\"limit_mb\":-1,\"used_bytes\":1048576,\"songs\":{\"on\":false,\"bytes\":0,\"songs\":0},\"parts\":[]}",
                        _ => "{\"ok\":true}"
                    };
                    var respBytes = System.Text.Encoding.UTF8.GetBytes(respBody);
                    var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {respBytes.Length}\r\nConnection: close\r\n\r\n";
                    var headerBytes = System.Text.Encoding.ASCII.GetBytes(header);
                    await stream.WriteAsync(headerBytes);
                    await stream.WriteAsync(respBytes);
                }
            }
        });

        using var api = new HttpTrackFerryApiClient($"http://127.0.0.1:{port}", bearerToken: "tok-member");
        Assert.True((await api.LoginAsync("secret")).Ok);
        Assert.True((await api.UpdateSpeakerOptionsAsync("spk1", "normal", true)).Ok);
        Assert.True((await api.TestSpeakerTakeoverAsync("spk1")).Ok);
        Assert.True((await api.SendSpeakerControlAsync("spk1", "prev")).Ok);

        // A9: session build object + missing songs[] + tv outputs merge + alias rename
        var sess = await api.GetSessionAsync();
        Assert.Equal("v1.20.0 (abc1234)", sess.BuildVersion);
        var missing = await api.GetMissingTracksAsync();
        Assert.Single(missing);
        Assert.Equal("青石巷", missing[0].Title);
        var tvs = await api.GetTvDevicesAsync();
        Assert.Single(tvs);
        Assert.True(tvs[0].Online);
        Assert.Equal("playing", tvs[0].Phase);
        Assert.Equal("夜渡潮声", tvs[0].CurrentTitle);
        Assert.Equal(66, tvs[0].Volume);
        Assert.True((await api.PairTvByCodeAsync("123456", "书房投影")).Ok);
        var remoteSnapshot = await api.GetRemotePlaybackSnapshotAsync(OutputTargetKind.AndroidTv, "tv-1");
        Assert.NotNull(remoteSnapshot);
        Assert.Equal("夜渡潮声", remoteSnapshot!.Title);
        Assert.True((await api.SendTvCommandAsync("tv-1", "pause")).Ok);

        // A6: AI config unpack + save + test with chat object
        var aiCfg = await api.GetAiConfigAsync();
        Assert.True(aiCfg.Enabled);
        Assert.Equal("问渡口", aiCfg.TriggerPhrase);
        Assert.Equal("chat", aiCfg.Provider);
        Assert.Equal("deepseek-chat", aiCfg.Model);
        Assert.True((await api.SaveAiConfigAsync(aiCfg, "sk-test")).Ok);
        var aiTest = await api.AskAiDemoAsync("你好", "客厅", aiCfg);
        Assert.True(aiTest.Ok);
        Assert.Contains("黑胶底噪", aiTest.Message);

        // A1 / A2 / A3 / A4 / A8
        var haTok = await api.GenerateHomeAssistantTokenAsync();
        Assert.True(haTok.Ok);
        Assert.Equal("real_server_ha_token_999", haTok.Token);
        var logs = await api.GetLogsAsync("info", null, "ok");
        Assert.Single(logs);
        var exp = await api.ExportConfigBackupAsync();
        Assert.True(exp.Ok);
        var imp = await api.ImportConfigBackupAsync(exp.Json, dryRun: true);
        Assert.True(imp.Ok);
        Assert.Equal(5, imp.Report!.AppliedSettings);

        var snap = await api.GetServerSettingsAsync();
        Assert.Equal("http://10.0.0.8:18561", snap.PublicBaseUrl);
        Assert.Equal(-1, snap.CacheLimitMb);
        Assert.Equal(2, snap.HomeAssistantConnected);
        Assert.Empty(snap.LibrarySources); // 绝不回退沙盒假数据

        var snooze = await api.SnoozeAlarmAsync(7);
        Assert.Contains("5 分钟", snooze.Message);
        Assert.True((await api.AcquireTrackToLibraryAsync("夜渡潮声", "林渡舟")).Ok);
        Assert.True((await api.CreateAlarmAsync("晨起", "d1", 7, 0, "cn_workday", "收藏", 35)).Ok);
        Assert.True((await api.ToggleAlarmAsync(7, true)).Ok);
        Assert.True((await api.CheckUpdateAsync()).Ok);
        var unconfirmed = await api.GetClientMeAsync();
        Assert.False(unconfirmed.User.IsAdmin);
        Assert.False(unconfirmed.Can.Settings);
        Assert.False((await api.SaveAccountAsync(0, "bad login", "", "temporary")).Ok);
        Assert.True((await api.SaveAccountAsync(0, "test-member", "测试成员", "test-only-pass")).Ok);
        Assert.True((await api.SetMemberAlarmsAsync(3, new[] { "room1", "room2" })).Ok);
        Assert.True((await api.SetListManagersAsync("list-1", new long[] { 2, 3 })).Ok);
        Assert.True((await api.SetMemberDisabledAsync(3, true)).Ok);
        Assert.True((await api.DeleteMemberAsync(3)).Ok);

        cts.Cancel();
        listener.Stop();
        await Task.WhenAny(serverTask, Task.Delay(300));

        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/login");
        Assert.Contains(recorded, r => r.Method == "PATCH" && r.Path == "/api/devices/spk1" && r.Body.Contains("\"hush\""));
        Assert.Contains(recorded, r => r.Method == "PATCH" && r.Path == "/api/devices/spk1" && r.Body.Contains("\"mp3\""));
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/devices/spk1/takeover-test" && r.Body.Contains("\"tone\""));
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/devices/spk1/control" && r.Body.Contains("\"previous\""));
        Assert.Contains(recorded, r => r.Method == "GET" && r.Path == "/api/client/v1/outputs");
        Assert.Contains(recorded, r => r.Method == "GET" && r.Path == "/api/client/v1/outputs/tv1/snapshot");
        Assert.Contains(recorded, r => r.Method == "PUT" && r.Path == "/api/ai-mode" &&
            System.Text.Json.JsonDocument.Parse(r.Body).RootElement.GetProperty("phrase").GetString() == "问渡口" &&
            System.Text.Json.JsonDocument.Parse(r.Body).RootElement.GetProperty("chat").GetProperty("kind").GetString() == "chat" &&
            System.Text.Json.JsonDocument.Parse(r.Body).RootElement.GetProperty("chat").GetProperty("key").GetString() == "sk-test");
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/ai-mode/test" && r.Body.Contains("\"chat\"") && r.Body.Contains("\"text\""));
        Assert.Contains(recorded, r => r.Method == "PUT" && r.Path == "/api/tv/devices/tv2" &&
            System.Text.Json.JsonDocument.Parse(r.Body).RootElement.GetProperty("name").GetString() == "书房投影");
        Assert.Contains(recorded, r => r.Method == "GET" && r.Path == "/api/client/v1/outputs/tv-1/snapshot");
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/client/v1/outputs/tv-1/commands" &&
            r.Body.Contains("\"wait_for_confirmation\":true"));
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/home/token");
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/acquire/tasks" && r.Body.Contains("\"songs\""));
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/alarms" && r.Body.Contains("\"weekdays_mask\":62"));
        Assert.Contains(recorded, r => r.Method == "PUT" && r.Path == "/api/alarms/7" && r.Body.Contains("\"enabled\":true"));
        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/update");
        Assert.Single(recorded, request => request.Method == "POST" && request.Path == "/api/users");
        Assert.Contains(recorded, request => request.Path == "/api/users/3/alarm-devices" && request.Body.Contains("\"device_ids\""));
        Assert.Contains(recorded, request => request.Path == "/api/lists/list-1/managers" && request.Body.Contains("\"user_ids\":[2,3]"));
        Assert.Contains(recorded, request => request.Method == "PATCH" && request.Path == "/api/users/3" && request.Body.Contains("\"disabled\":true"));
        Assert.Contains(recorded, request => request.Method == "DELETE" && request.Path == "/api/users/3");
    }

    [Fact]
    public async Task CoreMusicRepository_ShouldAlignClientV1SyncOutputsHandoffCommentsSearchAndFavorites()
    {
        var recorded = new List<(string Method, string Path, string Body)>();
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(cts.Token); }
                catch { break; }

                using (client)
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    var reqLine = await reader.ReadLineAsync();
                    if (string.IsNullOrWhiteSpace(reqLine)) continue;
                    var parts = reqLine.Split(' ');
                    var method = parts[0];
                    var path = parts[1];
                    int contentLen = 0;
                    string? line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(line["Content-Length:".Length..].Trim(), out contentLen);
                        }
                    }
                    var bodyChars = new char[contentLen];
                    if (contentLen > 0) await reader.ReadBlockAsync(bodyChars, 0, contentLen);
                    var body = new string(bodyChars);
                    lock (recorded) recorded.Add((method, path, body));

                    var respBody = (method, path) switch
                    {
                        ("GET", "/api/client/v1/ping") => "{\"server_id\":\"srv-1\",\"name\":\"Mock\",\"version\":\"1.20.0\",\"protocol_version\":1}",
                        ("GET", var pathValue) when pathValue.StartsWith("/api/client/v1/library/sync?since=0&") && (!pathValue.Contains("cursor=") || pathValue.Split('&').Contains("cursor=0")) => """{"version":2,"full_sync":true,"has_more":true,"next_cursor":1,"tracks":[{"id":1,"title":"第一首","artist":"林渡","album":"集","duration_ms":180000,"favorite":true}],"albums":[{"id":"a1","name":"集","artist":"林渡"}],"artists":[{"name":"林渡"}]}""",
                        ("GET", var pathValue) when pathValue.StartsWith("/api/client/v1/library/sync?since=0&") && pathValue.Split('&').Contains("cursor=1") => """{"version":2,"full_sync":true,"has_more":false,"next_cursor":0,"tracks":[{"id":2,"title":"第二首","artist":"林渡","album":"集","duration_ms":200000,"favorite":false}]}""",
                        ("GET", "/api/client/v1/outputs") => "{\"speakers\":[{\"id\":\"spk-1\",\"name\":\"客厅音箱\",\"kind\":\"oh2p\",\"online\":true}],\"tvs\":[{\"id\":\"tv-1\",\"name\":\"客厅电视\",\"kind\":\"tv\",\"online\":true}]}",
                        ("GET", var p) when p.StartsWith("/api/client/v1/comments?") => "{\"on\":true,\"total\":25,\"more\":true,\"items\":[{\"id\":99,\"user\":\"渡客\",\"text\":\"太好听了\",\"likes\":88,\"at\":1700000000000}]}",
                        ("GET", var p) when p.StartsWith("/api/client/v1/search?") => "{\"tracks\":[],\"online\":[{\"key\":\"netease:123\",\"source\":\"netease\",\"title\":\"晴天\",\"artist\":\"周杰伦\",\"duration_ms\":269000}],\"albums\":[{\"id\":\"a1\",\"name\":\"叶惠美\",\"artist\":\"周杰伦\"}],\"artists\":[{\"name\":\"周杰伦\"}]}",
                        ("POST", "/api/client/v1/handoff") when body.Contains("\"target_id\":\"unconfirmed\"") => "{\"command\":{\"state\":\"pending\"}}",
                        ("POST", "/api/client/v1/handoff") => "{\"confirmed\":true}",
                        ("DELETE", "/api/client/v1/favorites") => "{\"favorite\":false}",
                        ("GET", "/api/client/v1/favorites?from=0&limit=200") => """{"total":3,"tracks":[{"id":2}],"entries":[{"track":{"id":2}},{"key":"demo:3","state":"online"}]}""",
                        ("GET", "/api/client/v1/favorites?from=2&limit=200") => """{"total":3,"entries":[{"track":{"id":4}}]}""",
                        ("GET", "/api/client/v1/playlists/pl-guid-1") => """{"tracks":[{"id":2}],"entries":[{"track":{"id":2}},{"key":"demo:3","state":"online"},{"state":"missing"},{"track":{"id":2}}],"resume":{"index":3,"position_ms":42000}}""",
                        ("GET", "/api/client/v1/playlists?source=all") => """{"playlists":[{"guid":"pl-guid-1","name":"深夜","trackCount":12,"local":true},{"guid":"feiniu~demo","from":"示例音乐","name":"航线","trackCount":0}]}""",
                        ("GET", "/api/client/v1/playlists?source=local") => """{"playlists":[],"sources":[{"id":"local","name":"本地","can_create":true},{"id":"navidrome","name":"示例曲库","can_create":true},{"id":"folder","name":"只读"}]}""",
                        ("GET", "/api/here?source=library_random") => """{"songs":[{"id":2,"title":"晚风"},{"id":1,"title":"微光"}]}""",
                        ("GET", var pathValue) when pathValue.StartsWith("/api/lists/chart") => """{"entries":[{"state":"online","key":"subsonic-test:disc:7/track+2","title":"潮汐来信","source":"subsonic-test"},{"state":"online","key":"name:示例歌\t示例歌手","title":"示例歌","by_name":true}]}""",
                        _ => "{\"ok\":true}"
                    };
                    var respBytes = System.Text.Encoding.UTF8.GetBytes(respBody);
                    var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {respBytes.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(header));
                    await stream.WriteAsync(respBytes);
                }
            }
        });

        var testDataDir = Path.Combine(Path.GetTempPath(), "tf-win-api-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDataDir);
        var baseUrl = $"http://127.0.0.1:{port}";
        var router = new NetworkRouteManager();
        using var repo = new CoreMusicRepository(testDataDir, "test-pc", router);
        repo.ConfigureServer(new ServerEndpointConfig("srv-1", "Mock", baseUrl, "", "tok-1"));
        await router.EvaluateRouteAsync(forceWan: false);

        // P9: 两页分页同步合并
        var tracks = await repo.GetLibraryTracksAsync();
        Assert.Equal(2, tracks.Count);
        Assert.Equal(2, repo.SyncVersion);
        Assert.Equal(new[] { "1", "2" }, tracks.Select(track => track.Id).Order());
        // P2: outputs 解析 { speakers, tvs }
        var outputs = await repo.GetOutputTargetsAsync();
        Assert.Contains(outputs, o => o.Id == "spk-1" && o.Kind == OutputTargetKind.XiaoAiSpeaker);
        Assert.Contains(outputs, o => o.Id == "tv-1" && o.Kind == OutputTargetKind.AndroidTv);
        // P3: handoff 含 target_type 与 items
        Assert.True(await repo.HandoffToRemoteAsync(OutputTargetKind.AndroidTv, "tv-1", tracks, 0, TimeSpan.FromSeconds(15)));
        Assert.False(await repo.HandoffToRemoteAsync(OutputTargetKind.AndroidTv, "unconfirmed", tracks, 0, TimeSpan.Zero));
        // P4: comments 读 items[] 且传 tab=new
        var cmt = await repo.GetCommentsAsync("1", "第一首", "林渡", "new", 0);
        Assert.True(cmt.HasMore);
        Assert.Single(cmt.Items);
        Assert.Equal("太好听了", cmt.Items[0].Content);
        // P5: 已收藏曲目取消收藏发 DELETE
        var favAfter = await repo.ToggleFavoriteAsync("1");
        Assert.False(favAfter);
        // P6: search 完整解析 online/albums/artists
        var srch = await repo.SearchAsync("晴天");
        Assert.Single(srch.OnlineTracks);
        Assert.Single(srch.Albums);
        Assert.Single(srch.Artists);
        // P7: playlists 读 guid 和 trackCount
        var pls = await repo.GetPlaylistsAsync();
        Assert.Equal(2, pls.Count);
        Assert.Equal("feiniu", pls[1].SourceKind);
        var destinations = await repo.GetPlaylistDestinationsAsync();
        Assert.Equal(new[] { "local", "navidrome" }, destinations.Select(entry => entry.Id));
        Assert.Equal(new[] { "2", "1" }, (await repo.GetRandomLibraryTracksAsync()).Select(track => track.Id));
        using var chartClient = new HttpTrackFerryApiClient(baseUrl);
        var chart = await chartClient.GetChartTracksAsync("kuwo", "hot");
        Assert.Equal(new[] { "subsonic-test:disc:7/track+2", "name:示例歌\t示例歌手" }, chart.Select(track => track.Id));
        Assert.All(chart, track => Assert.True(track.IsOnlineSource));
        Assert.True(await repo.HandoffToRemoteAsync(OutputTargetKind.XiaoAiSpeaker, "spk-1", chart, 0, TimeSpan.Zero));
        Assert.Equal("pl-guid-1", pls[0].Id);
        Assert.Equal(12, pls[0].DisplayTrackCount);
        var favorites = await repo.GetFavoriteTracksAsync();
        Assert.Equal(new[] { "2", "demo:3", "4" }, favorites.Select(track => track.Id));
        Assert.All(favorites, track => Assert.True(track.IsFavorite));
        Assert.Equal("音质未知", favorites[1].QualityBadge);
        var detail = await repo.GetPlaylistDetailAsync(pls[0].Id);
        Assert.Equal(4, detail.Tracks.Count);
        Assert.Equal("demo:3", detail.Tracks[1].Id);
        Assert.True(detail.Tracks[2].IsMissing);
        Assert.Equal(3, detail.Index);
        Assert.Equal(TimeSpan.FromSeconds(42), detail.Position);

        cts.Cancel();
        listener.Stop();
        await Task.WhenAny(serverTask, Task.Delay(300));

        Assert.Contains(recorded, r => r.Method == "POST" && r.Path == "/api/client/v1/handoff" && r.Body.Contains("\"target_type\":\"tv\"") && r.Body.Contains("\"items\""));
        Assert.Contains(recorded, request => request.Method == "POST" && request.Path == "/api/client/v1/handoff" &&
            System.Text.Json.JsonDocument.Parse(request.Body).RootElement.GetProperty("items")[0].TryGetProperty("online", out var key)
            && key.GetString() == "subsonic-test:disc:7/track+2");
        Assert.Contains(recorded, r => r.Method == "DELETE" && r.Path == "/api/client/v1/favorites");
        Assert.Contains(recorded, r => r.Method == "GET" && r.Path.Contains("/api/client/v1/comments?") && r.Path.Contains("tab=new"));
    }
}
