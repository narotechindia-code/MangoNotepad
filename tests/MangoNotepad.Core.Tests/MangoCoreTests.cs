using System.Net;
using System.Text;
using System.Text.Json;
using MangoNotepad.Core.Cloud;
using MangoNotepad.Core.Formats;
using MangoNotepad.Core.Models;
using MangoNotepad.Core.Storage;
using Xunit;

namespace MangoNotepad.Core.Tests;

public sealed class EncodingAndMetricsTests
{
    [Fact]
    public void EncodingDetector_RoundTrips_AllSupportedEncodings()
    {
        string sample = "Hello MangoNotepad — नमस्ते 🌍\nLine 2\nLine 3";
        foreach (var enc in new[] { TextEncodingKind.Utf8, TextEncodingKind.Utf8Bom, TextEncodingKind.Utf16Le, TextEncodingKind.Utf16Be })
        {
            byte[] encoded = EncodingDetector.Encode(sample, enc, LineEndingKind.CrLf);
            var decoded = EncodingDetector.Decode(encoded);
            Assert.Equal(enc, decoded.Encoding);
            Assert.Equal(LineEndingKind.CrLf, decoded.LineEnding);
            Assert.Equal("Hello MangoNotepad — नमस्ते 🌍\r\nLine 2\r\nLine 3", decoded.Text);
        }
    }

    [Fact]
    public void EncodingDetector_Detects_LfAndCr()
    {
        Assert.Equal(LineEndingKind.Lf, EncodingDetector.DetectLineEnding("a\nb\nc"));
        Assert.Equal(LineEndingKind.Cr, EncodingDetector.DetectLineEnding("a\rb\rc"));
        Assert.Equal(LineEndingKind.CrLf, EncodingDetector.DetectLineEnding("a\r\nb\r\nc"));
    }

    [Fact]
    public void PlainTextMetrics_Computes_LinesColumnsWordsAndGoToOffset()
    {
        string text = "alpha beta\ngamma\ndelta epsilon";
        var stats = PlainTextMetrics.Compute(text, caretIndex: 13); // inside "gamma"
        Assert.Equal(2, stats.Line);
        Assert.Equal(3, stats.Column);
        Assert.Equal(3, stats.TotalLines);
        Assert.Equal(5, stats.Words);
        Assert.Equal(text.Length, stats.Characters);

        int offsetLine3 = PlainTextMetrics.GetOffsetForLine(text, 3);
        Assert.Equal("delta", text.Substring(offsetLine3, 5));
    }

    [Fact]
    public void PlainTextMetrics_FindAndReplaceAll_RespectsCaseAndWholeWord()
    {
        string text = "Cat cat scatter CAT";
        var next = PlainTextMetrics.FindNext(text, "cat", 0, matchCase: false, wrapAround: true, wholeWord: true);
        Assert.NotNull(next);
        Assert.Equal(0, next!.StartIndex);

        var (replaced, count) = PlainTextMetrics.ReplaceAll(text, "cat", "dog", matchCase: false, wholeWord: true);
        Assert.Equal(3, count);
        Assert.Equal("dog dog scatter dog", replaced);

        var (exact, exactCount) = PlainTextMetrics.ReplaceAll(text, "cat", "dog", matchCase: true, wholeWord: true);
        Assert.Equal(1, exactCount);
        Assert.Equal("Cat dog scatter CAT", exact);
    }
}

public sealed class MnoteFormatTests
{
    [Fact]
    public void MnoteSerializer_PersistsRichBlocks_Checklists_Tables_AndImages()
    {
        // Minimal 1x1 PNG header+bytes for testing binary image embedding
        byte[] fakePng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        var doc = new MnoteDocument { Title = "Rich Test" };
        var asset = MnoteSerializer.AddOrReuseImageAsset(doc, fakePng, ".png");

        // Deduplication check: adding the exact same image bytes reuses assetId
        var assetDup = MnoteSerializer.AddOrReuseImageAsset(doc, fakePng, ".png");
        Assert.Equal(asset.AssetId, assetDup.AssetId);
        Assert.Single(doc.Assets);

        var table = MnoteTableData.CreateDefault(2, 2);
        table.Rows[0][0] = "Item";
        table.Rows[0][1] = "Qty";
        table.Rows[1][0] = "Mango";
        table.Rows[1][1] = "12";

        doc.Blocks =
        [
            new MnoteBlock { Type = MnoteBlockType.Heading1, PlainText = "Project Spec", RtfContent = @"{\rtf1\b Project Spec\b0}" },
            new MnoteBlock
            {
                Type = MnoteBlockType.Checklist,
                ChecklistItems =
                [
                    new MnoteChecklistItem { Text = "Done task", IsChecked = true },
                    new MnoteChecklistItem { Text = "Pending task", IsChecked = false }
                ]
            },
            new MnoteBlock { Type = MnoteBlockType.Table, Table = table },
            new MnoteBlock { Type = MnoteBlockType.Image, ImageAssetId = asset.AssetId, ImageWidth = 360, ImageCaption = "Logo" }
        ];

        byte[] packageBytes = MnoteSerializer.SerializeToBytes(doc);
        var loaded = MnoteSerializer.DeserializeFromBytes(packageBytes);

        Assert.Equal(4, loaded.Blocks.Count);
        Assert.Equal("Project Spec", loaded.Blocks[0].PlainText);
        Assert.Contains(@"\b", loaded.Blocks[0].RtfContent);
        Assert.True(loaded.Blocks[1].ChecklistItems[0].IsChecked);
        Assert.False(loaded.Blocks[1].ChecklistItems[1].IsChecked);
        Assert.Equal("Mango", loaded.Blocks[2].Table!.Rows[1][0]);
        Assert.Equal("12", loaded.Blocks[2].Table!.Rows[1][1]);
        Assert.Equal(360, loaded.Blocks[3].ImageWidth);
        Assert.Equal("Logo", loaded.Blocks[3].ImageCaption);
        Assert.True(loaded.AssetBytes.ContainsKey(asset.AssetId));
        Assert.Equal(fakePng, loaded.AssetBytes[asset.AssetId]);
    }

    [Fact]
    public void MnoteSerializer_PrunesUnusedAssets()
    {
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var doc = new MnoteDocument();
        MnoteSerializer.AddOrReuseImageAsset(doc, png, ".png");
        Assert.Single(doc.Assets);

        byte[] serialized = MnoteSerializer.SerializeToBytes(doc);
        var reopened = MnoteSerializer.DeserializeFromBytes(serialized);
        Assert.Empty(reopened.Assets);
        Assert.Empty(reopened.AssetBytes);
    }

    [Fact]
    public void MnoteSerializer_RejectsCorruptedBytes()
    {
        Assert.ThrowsAny<Exception>(() => MnoteSerializer.DeserializeFromBytes(Encoding.UTF8.GetBytes("not a zip")));
    }

    [Fact]
    public void MnoteRecovery_RoundTripsAssets()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var doc = new MnoteDocument { Title = "Recovery" };
        var asset = MnoteSerializer.AddOrReuseImageAsset(doc, png, ".png");
        doc.Blocks.Add(new MnoteBlock { Type = MnoteBlockType.Image, ImageAssetId = asset.AssetId });

        string json = MnoteSerializer.SerializeForRecovery(doc);
        var restored = MnoteSerializer.DeserializeFromRecovery(json);
        Assert.Equal(png, restored.AssetBytes[asset.AssetId]);
    }
}

public sealed class StorageAndBackupTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly MangoDatabase _db;

    public StorageAndBackupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mango-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = AppPaths.CreateForTesting(_tempDir, isPortable: true);
        _db = new MangoDatabase(_paths.DatabasePath);
        _db.Initialize();
    }

    [Fact]
    public void Database_Integrity_And_Crud_Work()
    {
        Assert.True(_db.CheckIntegrity(out string msg));
        Assert.Equal("ok", msg);

        var doc = new DocumentRecord
        {
            Id = "doc-1",
            Title = "Meeting Notes",
            FilePath = Path.Combine(_tempDir, "meeting.txt"),
            Mode = DocumentMode.PlainText,
            PreviewText = "Agenda item one",
            IsPinned = true
        };
        _db.UpsertDocument(doc);

        Assert.Single(_db.GetPinnedDocuments());
        Assert.Single(_db.SearchDocuments("Agenda"));

        _db.SoftDeleteDocument("doc-1");
        Assert.Empty(_db.GetRecentDocuments());
        _db.RestoreDeletedDocument("doc-1");
        Assert.Single(_db.GetRecentDocuments());
    }

    [Fact]
    public void Database_PersistsTabs_ClosedTabs_AndRecoverySnapshots()
    {
        _db.SaveTabSession("main", [
            new TabSessionEntry { TabId = "t1", DocumentId = "d1", Title = "One.txt", IsActive = false, CaretIndex = 5 },
            new TabSessionEntry { TabId = "t2", DocumentId = "d2", Title = "Two.mnote", Mode = DocumentMode.Enhanced, IsActive = true }
        ]);
        var loaded = _db.LoadTabSession("main");
        Assert.Equal(2, loaded.Count);
        Assert.True(loaded[1].IsActive);
        Assert.Equal(DocumentMode.Enhanced, loaded[1].Mode);

        _db.PushClosedTab(new ClosedTabEntry { DocumentId = "d9", Title = "Closed.txt", RecoveryContent = "saved text" });
        var popped = _db.PopClosedTab();
        Assert.NotNull(popped);
        Assert.Equal("saved text", popped!.RecoveryContent);
        Assert.Null(_db.PopClosedTab());

        _db.SaveRecoverySnapshot(new RecoverySnapshot
        {
            DocumentId = "d1",
            Title = "Dirty.txt",
            ContentPayload = "unsaved work",
            IsDirty = true
        });
        Assert.Single(_db.GetDirtyRecoverySnapshots());
        _db.DeleteRecoverySnapshot("d1");
        Assert.Empty(_db.GetDirtyRecoverySnapshots());
    }

    [Fact]
    public async Task BackupArchive_CreatesAndRestoresWithChecksumVerification()
    {
        string sourceFile = Path.Combine(_tempDir, "notes.txt");
        await FileRepository.SavePlainTextAsync(sourceFile, "Important offline data", TextEncodingKind.Utf8, LineEndingKind.CrLf);

        _db.UpsertDocument(new DocumentRecord
        {
            Id = "b1",
            Title = "notes",
            FilePath = sourceFile,
            Mode = DocumentMode.PlainText
        });

        string archivePath = Path.Combine(_tempDir, "test-backup.mnbak");
        var createResult = await BackupArchiveService.CreateArchiveAsync(archivePath, _db);
        Assert.True(createResult.Success);
        Assert.Equal(1, createResult.DocumentsProcessed);
        Assert.True(File.Exists(archivePath));

        string restoreDir = Path.Combine(_tempDir, "restored");
        var restoreResult = await BackupArchiveService.RestoreArchiveAsync(archivePath, restoreDir, _db);
        Assert.True(restoreResult.Success);
        Assert.Equal(1, restoreResult.DocumentsProcessed);

        string restoredFile = Path.Combine(restoreDir, "notes.txt");
        Assert.True(File.Exists(restoredFile));
        Assert.Equal("Important offline data", await File.ReadAllTextAsync(restoredFile));
    }

    [Fact]
    public void DpapiCredentialVault_ProtectsAndReadsSecrets()
    {
        var vault = new DpapiCredentialVault(_paths.CredentialVaultFile);
        vault.SaveSecret("token", "secret-session-value");
        Assert.Equal("secret-session-value", vault.ReadSecret("token"));
        vault.DeleteSecret("token");
        Assert.Null(vault.ReadSecret("token"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}

public sealed class NaroSpaceAuthTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    [Fact]
    public async Task AuthClient_HandlesLogin_Me_AndExpiredSession()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"mango-auth-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var vault = new DpapiCredentialVault(Path.Combine(temp, "vault.dat"));
            bool expired = false;

            using var http = new HttpClient(new StubHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath == NaroSpaceConfig.LoginPath)
                {
                    return Json(HttpStatusCode.OK, new
                    {
                        ok = true,
                        sessionToken = "tok-123",
                        user = new { uid = "NT-0001", username = "tester", email = "t@narotech.in", displayName = "Tester" }
                    });
                }
                if (req.RequestUri.AbsolutePath == NaroSpaceConfig.MePath)
                {
                    return expired
                        ? Json(HttpStatusCode.Unauthorized, new { ok = false, error = "Unauthorized" })
                        : Json(HttpStatusCode.OK, new { ok = true, user = new { uid = "NT-0001", username = "tester", email = "t@narotech.in", displayName = "Tester" } });
                }
                return Json(HttpStatusCode.OK, new { ok = true });
            }));

            using var client = new NaroSpaceAuthClient(vault, http);
            var (ok, _) = await client.LoginWithPasswordAsync("tester", "password123");
            Assert.True(ok);
            Assert.True(client.Session.IsConnected);
            Assert.Equal("NT-0001", client.Session.User!.Uid);

            expired = true;
            var (meOk, isExpired, _) = await client.RefreshCurrentUserAsync();
            Assert.False(meOk);
            Assert.True(isExpired);
            Assert.True(client.Session.IsExpired);

            await client.DisconnectAsync();
            Assert.False(client.Session.IsConnected);
            Assert.Null(vault.ReadSecret("narospace_session_token"));
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    [Fact]
    public void NaroSpaceBackupService_DoesNotFakeCloudUploads()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"mango-bak-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var paths = AppPaths.CreateForTesting(temp);
            using var db = new MangoDatabase(paths.DatabasePath);
            db.Initialize();
            var vault = new DpapiCredentialVault(paths.CredentialVaultFile);
            using var auth = new NaroSpaceAuthClient(vault);
            var service = new NaroSpaceBackupService(db, auth, paths);
            Assert.False(service.IsCloudBackupEndpointAvailable);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    [Fact]
    public void NaroSpaceOAuthClient_GeneratesValidPkceS256AndAuthorizeUrl()
    {
        var (verifier, challenge) = NaroSpaceOAuthClient.GeneratePkcePair();
        Assert.True(verifier.Length >= 43);
        Assert.False(verifier.Contains('+') || verifier.Contains('/') || verifier.Contains('='));
        Assert.False(challenge.Contains('+') || challenge.Contains('/') || challenge.Contains('='));

        byte[] expectedDigest = System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        string expectedChallenge = Convert.ToBase64String(expectedDigest).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        Assert.Equal(expectedChallenge, challenge);

        var temp = Path.Combine(Path.GetTempPath(), $"mango-oauth-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var vault = new DpapiCredentialVault(Path.Combine(temp, "vault.dat"));
            using var oauth = new NaroSpaceOAuthClient(vault);
            string url = oauth.BuildAuthorizeUrl(challenge, "st123", "n456");
            Assert.Contains("code_challenge_method=S256", url);
            Assert.Contains($"code_challenge={challenge}", url);
            Assert.Contains("state=st123", url);
            Assert.Contains("nonce=n456", url);
            Assert.Contains(Uri.EscapeDataString(NaroSpaceConfig.LoopbackRedirectUri), url);

            string fp1 = NaroSpaceOAuthClient.ComputeTokenFingerprint("tok-a", "user-1");
            string fp2 = NaroSpaceOAuthClient.ComputeTokenFingerprint("tok-a", "user-1");
            string fp3 = NaroSpaceOAuthClient.ComputeTokenFingerprint("tok-b", "user-1");
            Assert.Equal(64, fp1.Length);
            Assert.Equal(fp1, fp2);
            Assert.NotEqual(fp1, fp3);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MnoteDocument_HasRichContent_DistinguishesPlainVsRich()
    {
        var plain = MnoteDocument.FromPlainText("Just plain text\nSecond line", "id1", "Plain");
        Assert.False(plain.HasRichContent());

        // Default unformatted RTF control words must NOT falsely trigger rich mode
        plain.Blocks[0].RtfContent = @"{\rtf1\ansi\b0\i0\ulnone\strike0 Just plain text\par}";
        Assert.False(plain.HasRichContent());

        plain.Blocks[0].RtfContent = @"{\rtf1\ansi\b Bold text\b0\par}";
        Assert.True(plain.HasRichContent());

        var withTable = MnoteDocument.FromPlainText("Intro", "id2", "Table");
        withTable.Blocks.Add(new MnoteBlock { Type = MnoteBlockType.Table, Table = MnoteTableData.CreateDefault() });
        Assert.True(withTable.HasRichContent());
    }

    [Fact]
    public void DocumentExporters_GenerateValidMarkdownDocxAndPdf()
    {
        var doc = new MnoteDocument
        {
            Title = "Export Test",
            GridStyle = GridOverlayStyle.Dots,
            Blocks =
            [
                new MnoteBlock { Type = MnoteBlockType.Title, PlainText = "Quarterly Plan" },
                new MnoteBlock { Type = MnoteBlockType.Paragraph, PlainText = "Executive summary paragraph." },
                new MnoteBlock
                {
                    Type = MnoteBlockType.Table,
                    Table = new MnoteTableData
                    {
                        HasHeaderRow = true,
                        Style = new MnoteTableStyle { HeaderBgHex = "#FF6A00", HeaderTextHex = "#FFFFFF", BorderColorHex = "#333333", StripedRows = true },
                        Rows = [["Owner", "Status"], ["NaroTech", "Shipped"]]
                    }
                },
                new MnoteBlock { Type = MnoteBlockType.Divider, Divider = new MnoteDividerData { Style = MnoteDividerStyle.Dashed, ColorHex = "#FF6A00" } },
                new MnoteBlock { Type = MnoteBlockType.PageBreak },
                new MnoteBlock { Type = MnoteBlockType.Shape, Shape = new MnoteShapeData { Kind = MnoteShapeKind.Star, Label = "Milestone", FillColorHex = "#FF8C1A", DropShadow = true, Opacity = 0.9 } }
            ]
        };

        // 1. Markdown
        string md = DocumentExporters.ExportMarkdown(doc);
        Assert.Contains("# Quarterly Plan", md);
        Assert.Contains("| Owner | Status |", md);
        Assert.Contains("---", md);

        // 2. DOCX (valid OOXML ZIP containing word/document.xml)
        byte[] docx = DocumentExporters.ExportDocxBytes(doc);
        Assert.True(docx.Length > 500);
        using (var ms = new MemoryStream(docx))
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read))
        {
            Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
            Assert.NotNull(zip.GetEntry("word/document.xml"));
        }

        // 3. PDF (valid %PDF-1.4 with %%EOF and 2 pages due to PageBreak)
        byte[] pdf = DocumentExporters.ExportPdfBytes(doc);
        string pdfText = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", pdfText);
        Assert.Contains("/Count 2", pdfText);
        Assert.Contains("%%EOF", pdfText);

        // 4. Schema v2 round-trip preserves GridStyle, Table Style, Shape, Divider
        byte[] mnote = MnoteSerializer.SerializeToBytes(doc);
        var loaded = MnoteSerializer.DeserializeFromBytes(mnote);
        Assert.Equal(GridOverlayStyle.Dots, loaded.GridStyle);
        Assert.Equal("#FF6A00", loaded.Blocks[2].Table!.Style.HeaderBgHex);
        Assert.Equal(MnoteShapeKind.Star, loaded.Blocks[5].Shape!.Kind);
        Assert.Equal("Milestone", loaded.Blocks[5].Shape!.Label);
    }

    [Fact]
    public void UpdateService_ComparesVersionsCorrectly()
    {
        Assert.True(UpdateService.IsNewerVersion("26.12.26", "26.12.25"));
        Assert.True(UpdateService.IsNewerVersion("v27.01.01", "26.12.25"));
        Assert.False(UpdateService.IsNewerVersion("26.12.25", "26.12.25"));
        Assert.False(UpdateService.IsNewerVersion("v26.12.25", "26.12.25"));
        Assert.False(UpdateService.IsNewerVersion("26.12.24", "26.12.25"));
        Assert.True(UpdateService.IsNewerVersion("26.12.25.1", "26.12.25"));
    }

    private static HttpResponseMessage Json(HttpStatusCode code, object body) =>
        new(code) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}
