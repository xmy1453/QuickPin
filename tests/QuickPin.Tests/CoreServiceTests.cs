using System;
using System.IO;
using System.Linq;
using QuickPin.Data;
using QuickPin.Helpers;
using QuickPin.Models;
using QuickPin.Services;
using QuickPin.ViewModels;
using Xunit;

namespace QuickPin.Tests;

public sealed class CoreServiceTests : IDisposable
{
    private readonly string _tempDir;

    public CoreServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "QuickPinTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore Windows SQLite file handle timing
        }
    }

    [Fact]
    public void TagParser_ExtractsPriorityTagsAndMultilineNote()
    {
        var parsed = TagParser.Parse("! 完成季度复盘 #工作 #重要\n附上Q4数据图表");

        Assert.Equal("完成季度复盘", parsed.CleanContent);
        Assert.Equal("附上Q4数据图表", parsed.Note);
        Assert.Equal(1, parsed.Priority);
        Assert.Equal("工作,重要", parsed.TagsRaw);
    }

    [Fact]
    public void TagParser_DetectsHttpAndHttpsUrls()
    {
        Assert.True(TagParser.IsUrl("https://apple.com/macos"));
        Assert.True(TagParser.IsUrl("http://localhost:8080/api"));
        Assert.False(TagParser.IsUrl("not a url https://example.com"));
        Assert.False(TagParser.IsUrl("plain text"));
    }

    [Fact]
    public void DatabaseAndViewModel_AutoSavesImmediatelyAcrossRestart()
    {
        using (var db = new DatabaseService(_tempDir))
        using (var undo = new UndoService(enableUiTimer: false))
        using (var vm = new MainViewModel(db, undo, enableTimers: false))
        {
            vm.ThemeMode = ThemeMode.Dark;
            vm.WindowOpacity = 0.85;
            vm.ZoomFactor = 1.15;
            vm.AddTodoFromInput("买牛奶 #生活");
            vm.AddTodoFromInput("! 提交发布包 #工作");
            vm.UpdateWindowBounds(120, 80, 420, 610);
            vm.FlushAllOnExit();
        }

        using var db2 = new DatabaseService(_tempDir);
        using var undo2 = new UndoService(enableUiTimer: false);
        using var vm2 = new MainViewModel(db2, undo2, enableTimers: false);

        Assert.Equal(ThemeMode.Dark, vm2.ThemeMode);
        Assert.Equal(0.85, vm2.WindowOpacity);
        Assert.Equal(1.15, vm2.ZoomFactor);
        Assert.Equal(120, vm2.Settings.WindowLeft);
        Assert.Equal(420, vm2.Settings.WindowWidth);
        Assert.Equal(2, vm2.VisibleActiveTodos.Count);
        Assert.Contains(vm2.VisibleActiveTodos, t => t.Content == "提交发布包" && t.IsHighPriority);
    }

    [Fact]
    public void ArchiveTodo_CanBeUndoneWithin3Seconds()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        var todo = vm.AddTodoFromInput("准备周会材料")!;
        vm.ArchiveTodo(todo);

        Assert.True(vm.IsUndoVisible);
        Assert.Empty(vm.VisibleActiveTodos);
        Assert.Single(vm.VisibleArchivedTodos);

        // Undo within 3s window
        Assert.True(undo.Undo());
        Assert.False(vm.IsUndoVisible);
        Assert.Single(vm.VisibleActiveTodos);
        Assert.Empty(vm.VisibleArchivedTodos);

        // Verify persisted as unarchived in SQLite
        var reloaded = db.GetAllTodos().Single(t => t.Id == todo.Id);
        Assert.False(reloaded.IsArchived);
    }

    [Fact]
    public void DeleteTodo_UndoWithin3SecondsRestores_After3SecondsCommitsPermanentDelete()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        var t1 = vm.AddTodoFromInput("临时任务 A")!;
        vm.DeleteTodo(t1);

        Assert.Empty(vm.VisibleActiveTodos);
        Assert.True(vm.IsUndoVisible);

        // Undo at 1.5s -> should restore cleanly
        undo.AdvanceForTesting(undo.ActiveAction!.CreatedAt.AddSeconds(1.5));
        Assert.True(vm.IsUndoVisible);
        Assert.True(undo.Undo());
        Assert.Single(vm.VisibleActiveTodos);
        Assert.Single(db.GetAllTodos());

        // Delete again and let 3.0s expire -> permanently removed from DB
        vm.DeleteTodo(t1);
        undo.AdvanceForTesting(undo.ActiveAction!.CreatedAt.AddSeconds(3.05));
        Assert.False(vm.IsUndoVisible);
        Assert.Empty(vm.VisibleActiveTodos);
        Assert.Empty(db.GetAllTodos());
    }

    [Fact]
    public void ArchiveAllCompleted_AndClearArchive_BothSupportUndo()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        var t1 = vm.AddTodoFromInput("任务1")!;
        var t2 = vm.AddTodoFromInput("任务2")!;
        vm.ToggleTodoDone(t1);
        vm.ToggleTodoDone(t2);

        vm.ArchiveAllCompletedTodos();
        Assert.Equal(2, vm.VisibleArchivedTodos.Count);
        Assert.Empty(vm.VisibleCompletedTodos);

        // Undo batch archive
        Assert.True(undo.Undo());
        Assert.Equal(2, vm.VisibleCompletedTodos.Count);
        Assert.Empty(vm.VisibleArchivedTodos);

        // Re-archive then clear archive and undo clear
        vm.ArchiveAllCompletedTodos();
        vm.ClearArchive();
        Assert.Equal(0, vm.ArchiveCount);
        Assert.True(undo.Undo());
        Assert.Equal(2, vm.ArchiveCount);
    }

    [Fact]
    public void DragReorder_UpdatesOrderAndPersists()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        var a = vm.AddTodoFromInput("第一项")!;
        var b = vm.AddTodoFromInput("第二项")!;
        var c = vm.AddTodoFromInput("第三项")!;
        // Newly added items are prepended: [c, b, a]
        Assert.Equal(new[] { c.Id, b.Id, a.Id }, vm.VisibleActiveTodos.Select(t => t.Id).ToArray());

        // Drag 'a' before 'c'
        vm.ReorderTodo(a, c, insertAfter: false);
        Assert.Equal(new[] { a.Id, c.Id, b.Id }, vm.VisibleActiveTodos.Select(t => t.Id).ToArray());

        // Reload fresh DB check
        var persistedIds = db.GetAllTodos().Select(t => t.Id).ToArray();
        Assert.Equal(new[] { a.Id, c.Id, b.Id }, persistedIds);
    }

    [Fact]
    public void ClipboardVault_DeduplicatesPrunesPreservesPinnedAndConvertsToTodo()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);
        vm.Settings.ClipboardMaxHistory = 2;

        var c1 = new ClipItem { ClipType = ClipType.Text, Content = "常用邮箱 test@example.com", ContentHash = ClipboardMonitorService.ComputeSha256("常用邮箱 test@example.com") };
        var c2 = new ClipItem { ClipType = ClipType.Link, Content = "https://developer.apple.com", ContentHash = ClipboardMonitorService.ComputeSha256("https://developer.apple.com") };
        var c3 = new ClipItem { ClipType = ClipType.Text, Content = "临时段落 1", ContentHash = ClipboardMonitorService.ComputeSha256("临时段落 1") };
        var c4 = new ClipItem { ClipType = ClipType.Text, Content = "临时段落 2", ContentHash = ClipboardMonitorService.ComputeSha256("临时段落 2") };

        vm.HandleCapturedClip(c1);
        var savedC1 = vm.VisibleClips.Single();
        vm.ToggleClipPin(savedC1); // Pin c1 so it's never pruned

        vm.HandleCapturedClip(c2);
        vm.HandleCapturedClip(c3);
        vm.HandleCapturedClip(c4);

        // Unpinned history capped at 2 (c3, c4) + pinned c1 = 3 total
        Assert.Equal(3, vm.VisibleClips.Count);
        Assert.Contains(vm.VisibleClips, c => c.Id == savedC1.Id && c.IsPinned);

        // Duplicate capture bumps use count instead of inserting new row
        vm.HandleCapturedClip(new ClipItem
        {
            ClipType = ClipType.Text,
            Content = "临时段落 2",
            ContentHash = ClipboardMonitorService.ComputeSha256("临时段落 2")
        });
        Assert.Equal(3, vm.VisibleClips.Count);
        Assert.Equal(2, vm.VisibleClips.First(c => c.Content == "临时段落 2").UseCount);

        // Convert clip to todo
        vm.ConvertClipToTodo(vm.VisibleClips.First(c => c.Content == "临时段落 2"));
        Assert.Single(vm.VisibleActiveTodos);
        Assert.Equal("临时段落 2", vm.VisibleActiveTodos[0].Content);

        // Unified search filters clips & todos
        vm.SearchQuery = "邮箱";
        Assert.Single(vm.VisibleClips);
        Assert.Empty(vm.VisibleActiveTodos);
    }

    [Fact]
    public void ExportMarkdownAndJson_ProducesValidFiles()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        vm.AddTodoFromInput("写文档 #工作");
        var md = db.ExportToMarkdown();
        var json = db.ExportToJson();

        Assert.True(File.Exists(md));
        Assert.True(File.Exists(json));
        Assert.Contains("写文档", File.ReadAllText(md));
        Assert.Contains("写文档", File.ReadAllText(json));
    }

    [Fact]
    public void Categories_DefaultAll_CreateAssignFilterAndDeleteWith3sUndo()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        // Default view must be "全部"
        Assert.True(vm.IsAllCategorySelected);
        Assert.Null(vm.SelectedCategoryId);

        var work = vm.CreateCategory("工作", "#007AFF")!;
        var life = vm.CreateCategory("生活", "#34C759")!;
        Assert.Equal(2, vm.Categories.Count);

        // Add todo in "全部" then assign to work
        var t1 = vm.AddTodoFromInput("评审接口文档")!;
        Assert.Null(t1.CategoryId);
        vm.AssignTodoCategory(t1, work.Id);
        Assert.Equal(work.Id, t1.CategoryId);
        Assert.Equal("工作", t1.CategoryName);

        // Switch to "生活" category -> newly added todo automatically belongs to "生活"
        vm.SelectedCategoryId = life.Id;
        var t2 = vm.AddTodoFromInput("买水果")!;
        Assert.Equal(life.Id, t2.CategoryId);
        Assert.Single(vm.VisibleActiveTodos);
        Assert.Equal("买水果", vm.VisibleActiveTodos[0].Content);

        // Back to "全部" shows both
        vm.SelectedCategoryId = null;
        Assert.Equal(2, vm.VisibleActiveTodos.Count);

        // Delete category -> 3s Undo restores category AND its todos' category assignment
        vm.DeleteCategory(work);
        Assert.Single(vm.Categories);
        Assert.Null(t1.CategoryId);
        Assert.True(vm.IsUndoVisible);

        Assert.True(undo.Undo());
        Assert.Equal(2, vm.Categories.Count);
        Assert.Equal(work.Id, t1.CategoryId);
    }

    [Fact]
    public void FoldTodos_SingleLinePerItemAndGlobalTogglePersistAcrossRestart()
    {
        long todoId;
        using (var db = new DatabaseService(_tempDir))
        using (var undo = new UndoService(enableUiTimer: false))
        using (var vm = new MainViewModel(db, undo, enableTimers: false))
        {
            var t1 = vm.AddTodoFromInput("长计划一\n详细备注第一行")!;
            var t2 = vm.AddTodoFromInput("长计划二\n详细备注第二行")!;
            todoId = t1.Id;

            Assert.False(t1.IsFolded);
            vm.ToggleTodoFold(t1);
            Assert.True(t1.IsFolded);
            Assert.False(t2.IsFolded);

            // Global compact folds all remaining unfolded items to 1 line
            vm.ToggleGlobalCompactTodos();
            Assert.True(vm.GlobalCompactTodos);
            Assert.True(t1.IsFolded);
            Assert.True(t2.IsFolded);
            vm.FlushAllOnExit();
        }

        using var db2 = new DatabaseService(_tempDir);
        using var undo2 = new UndoService(enableUiTimer: false);
        using var vm2 = new MainViewModel(db2, undo2, enableTimers: false);

        Assert.True(vm2.GlobalCompactTodos);
        Assert.True(vm2.VisibleActiveTodos.Single(t => t.Id == todoId).IsFolded);
    }

    [Fact]
    public void CustomTags_CreateOneClickTaggingAndMultiSelectCheckFilter()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        var urgent = vm.CreateCustomTag("紧急", "#FF3B30")!;
        var design = vm.CreateCustomTag("设计", "#AF52DE")!;
        Assert.Equal(2, vm.TagLibrary.Count);

        var t1 = vm.AddTodoFromInput("修复崩溃")!;
        var t2 = vm.AddTodoFromInput("打磨苹果风卡片")!;
        var t3 = vm.AddTodoFromInput("普通事项")!;

        // One-click tagging on todos
        vm.ToggleTagOnTodo(t1, urgent.Name);
        vm.ToggleTagOnTodo(t2, design.Name);
        Assert.Contains("紧急", t1.Tags);
        Assert.Contains("设计", t2.Tags);

        // Check single tag -> filters immediately
        vm.ToggleTagFilter(urgent);
        Assert.True(vm.HasCheckedTags);
        Assert.Single(vm.VisibleActiveTodos);
        Assert.Equal(t1.Id, vm.VisibleActiveTodos[0].Id);

        // Multi-select second tag -> shows matching todos for checked tags
        vm.ToggleTagFilter(design);
        Assert.Equal(2, vm.CheckedTagCount);
        Assert.Equal(2, vm.VisibleActiveTodos.Count);
        Assert.DoesNotContain(vm.VisibleActiveTodos, t => t.Id == t3.Id);

        // Clear checked tags -> back to All
        vm.ClearCheckedTags();
        Assert.False(vm.HasCheckedTags);
        Assert.Equal(3, vm.VisibleActiveTodos.Count);
    }

    [Fact]
    public void LivePhoneStyleDrag_CancelRestoresAndCommitPersistsOrder()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        var a = vm.AddTodoFromInput("A")!;
        var b = vm.AddTodoFromInput("B")!;
        var c = vm.AddTodoFromInput("C")!;
        // Order: [C, B, A]
        Assert.Equal(new[] { c.Id, b.Id, a.Id }, vm.VisibleActiveTodos.Select(t => t.Id).ToArray());

        // Drag C down to bottom then press Esc cancel -> restores [C, B, A]
        vm.BeginLiveDrag();
        Assert.True(vm.LiveMoveActiveTodo(0, 2));
        Assert.Equal(new[] { b.Id, a.Id, c.Id }, vm.VisibleActiveTodos.Select(t => t.Id).ToArray());
        vm.CancelLiveDragOrder();
        Assert.Equal(new[] { c.Id, b.Id, a.Id }, vm.VisibleActiveTodos.Select(t => t.Id).ToArray());

        // Drag C down to bottom and commit -> persists [B, A, C]
        vm.BeginLiveDrag();
        vm.LiveMoveActiveTodo(0, 2);
        vm.CommitLiveDragOrder();
        var persisted = db.GetAllTodos().Select(t => t.Id).ToArray();
        Assert.Equal(new[] { b.Id, a.Id, c.Id }, persisted);
    }

    [Fact]
    public void LegacyV1Database_AutoMigratesCategoryAndFoldColumnsSafely()
    {
        var dbFile = Path.Combine(_tempDir, "quickpin.db");
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbFile}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE todos (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    content TEXT NOT NULL,
                    note TEXT NOT NULL DEFAULT '',
                    is_done INTEGER NOT NULL DEFAULT 0,
                    is_pinned INTEGER NOT NULL DEFAULT 0,
                    is_archived INTEGER NOT NULL DEFAULT 0,
                    priority INTEGER NOT NULL DEFAULT 0,
                    tags TEXT NOT NULL DEFAULT '',
                    sort_order REAL NOT NULL DEFAULT 0,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    completed_at TEXT NULL,
                    archived_at TEXT NULL
                );
                INSERT INTO todos (content, created_at, updated_at) VALUES ('旧版数据', '2026-12-20T10:00:00', '2026-12-20T10:00:00');
                """;
            cmd.ExecuteNonQuery();
        }

        using var db = new DatabaseService(_tempDir);
        var todos = db.GetAllTodos();
        Assert.Single(todos);
        Assert.Equal("旧版数据", todos[0].Content);
        Assert.Null(todos[0].CategoryId);
        Assert.False(todos[0].IsFolded);
    }

    [Fact]
    public void ClipboardMonitor_ExcludesPrivacyMarkedDataObjects()
    {
        var normalData = new System.Windows.DataObject();
        normalData.SetText("normal clipboard text");
        Assert.False(ClipboardMonitorService.ShouldExcludeFromMonitoring(normalData));

        var excludedData = new System.Windows.DataObject();
        excludedData.SetText("s3cr3t-password!");
        excludedData.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[] { 1, 0, 0, 0 }));
        Assert.True(ClipboardMonitorService.ShouldExcludeFromMonitoring(excludedData));

        var noHistoryData = new System.Windows.DataObject();
        noHistoryData.SetText("another-secret");
        noHistoryData.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        Assert.True(ClipboardMonitorService.ShouldExcludeFromMonitoring(noHistoryData));

        var viewerIgnoreData = new System.Windows.DataObject();
        viewerIgnoreData.SetText("keepass-secret");
        viewerIgnoreData.SetData("Clipboard Viewer Ignore", "QuickVault");
        Assert.True(ClipboardMonitorService.ShouldExcludeFromMonitoring(viewerIgnoreData));
    }

    [Fact]
    public void TagParser_BatchFormats_RecognizesNumberLetterSymbolAndInlineLists()
    {
        var numbered = TagParser.ParseBatch("1. 买菜 #生活\n2. 做饭\n1.2. 洗碗");
        Assert.Equal(3, numbered.Count);
        Assert.Equal("买菜", numbered[0].CleanContent);
        Assert.Equal("生活", numbered[0].TagsRaw);
        Assert.Equal("做饭", numbered[1].CleanContent);
        Assert.Equal("洗碗", numbered[2].CleanContent);

        var letters = TagParser.ParseBatch("a. 设计原型\nb. 评审接口\na.b. 开发联调");
        Assert.Equal(3, letters.Count);
        Assert.Equal("设计原型", letters[0].CleanContent);
        Assert.Equal("评审接口", letters[1].CleanContent);
        Assert.Equal("开发联调", letters[2].CleanContent);

        var symbols = TagParser.ParseBatch("*.*. 任务一\n*.*. 任务二\n#.#. 任务三\n# 任务四");
        Assert.Equal(4, symbols.Count);
        Assert.Equal("任务一", symbols[0].CleanContent);
        Assert.Equal("任务三", symbols[2].CleanContent);
        Assert.Equal("任务四", symbols[3].CleanContent);

        var pipes = TagParser.ParseBatch("| 早上开会\n|整理文档\n|| 提交周报");
        Assert.Equal(3, pipes.Count);
        Assert.Equal("早上开会", pipes[0].CleanContent);
        Assert.Equal("整理文档", pipes[1].CleanContent);
        Assert.Equal("提交周报", pipes[2].CleanContent);

        var inline = TagParser.ParseBatch("1. 早起 2. 跑步 3. 吃早餐");
        Assert.Equal(3, inline.Count);
        Assert.Equal("早起", inline[0].CleanContent);
        Assert.Equal("跑步", inline[1].CleanContent);
        Assert.Equal("吃早餐", inline[2].CleanContent);

        // Single todo with #工作 tag must NOT be split or stripped as list marker
        var singleTagged = TagParser.ParseBatch("#工作 完成报告");
        Assert.Single(singleTagged);
        Assert.Equal("完成报告", singleTagged[0].CleanContent);
        Assert.Equal("工作", singleTagged[0].TagsRaw);
    }

    [Fact]
    public void BatchAddAndTagBrush_CreatesSequenceAndPaintsColoredDisplayTags()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        vm.AddTodoFromInput("1. 需求梳理\n2. 界面开发\n3. 发布测试");
        Assert.Equal(3, vm.VisibleActiveTodos.Count);
        Assert.Equal(new[] { "需求梳理", "界面开发", "发布测试" },
            vm.VisibleActiveTodos.Select(t => t.Content).ToArray());

        var urgent = vm.CreateCustomTag("加急", "#FF3B30")!;
        vm.IsTagBrushActive = true;
        Assert.True(vm.IsTagBrushActive);
        Assert.True(urgent.IsChecked); // Single tag auto-selected for brush

        // Brush mode must keep all todos visible while sweeping tags
        Assert.Equal(3, vm.VisibleActiveTodos.Count);

        var addedFirst = vm.ApplyBrushToTodo(vm.VisibleActiveTodos[0]);
        var addedDup = vm.ApplyBrushToTodo(vm.VisibleActiveTodos[0]);
        var addedSecond = vm.ApplyBrushToTodo(vm.VisibleActiveTodos[2]);

        Assert.Equal(1, addedFirst);
        Assert.Equal(0, addedDup);
        Assert.Equal(1, addedSecond);

        // DisplayTags carries exact custom ColorHex for compact color dots and full expanded chips
        var badge = Assert.Single(vm.VisibleActiveTodos[0].DisplayTags);
        Assert.Equal("加急", badge.Name);
        Assert.Equal("#FF3B30", badge.ColorHex);
        Assert.Empty(vm.VisibleActiveTodos[1].DisplayTags);
        Assert.Single(vm.VisibleActiveTodos[2].DisplayTags);

        // Brush erase mode removes checked tag in one click/sweep
        vm.IsTagBrushEraseMode = true;
        Assert.Equal(1, vm.RemoveBrushFromTodo(vm.VisibleActiveTodos[0]));
        Assert.Equal(0, vm.RemoveBrushFromTodo(vm.VisibleActiveTodos[0]));
        Assert.Empty(vm.VisibleActiveTodos[0].DisplayTags);

        // Clicking tag pill inside an expanded todo removes that tag directly
        vm.RemoveTagFromTodo(vm.VisibleActiveTodos[2], "加急");
        Assert.Empty(vm.VisibleActiveTodos[2].DisplayTags);

        // Turning off brush resets erase mode cleanly
        vm.IsTagBrushActive = false;
        Assert.False(vm.IsTagBrushEraseMode);
    }

    [Fact]
    public void BatchImport_PlainLinesAndSmartPrefixes_ImportsIntoSelectedCategory()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        var work = vm.CreateCategory("备忘录", "#007AFF")!;
        var plainMemo = "整理周报\n预约牙医\n续费域名";
        var parsedPlain = TagParser.ParseImportText(plainMemo, splitPlainLines: true);
        Assert.Equal(3, parsedPlain.Count);

        var added = vm.AddBatchTodos(parsedPlain, work.Id);
        Assert.Equal(3, added);
        Assert.All(vm.VisibleActiveTodos, t => Assert.Equal(work.Id, t.CategoryId));
        Assert.Equal(new[] { "整理周报", "预约牙医", "续费域名" },
            vm.VisibleActiveTodos.Select(t => t.Content).ToArray());

        // With splitPlainLines = false, plain lines remain 1 todo with notes
        var singleWithNote = TagParser.ParseImportText(plainMemo, splitPlainLines: false);
        Assert.Single(singleWithNote);
        Assert.Equal("整理周报", singleWithNote[0].CleanContent);
    }

    [Fact]
    public void ClipboardMultiSelect_SelectAllBatchArchiveAndDeleteWith3sUndo()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        vm.HandleCapturedClip(new ClipItem { Content = "片段1", ContentHash = ClipboardMonitorService.ComputeSha256("片段1") });
        vm.HandleCapturedClip(new ClipItem { Content = "片段2", ContentHash = ClipboardMonitorService.ComputeSha256("片段2") });
        vm.HandleCapturedClip(new ClipItem { Content = "片段3", ContentHash = ClipboardMonitorService.ComputeSha256("片段3") });

        vm.IsClipSelectMode = true;
        vm.ToggleSelectAllVisibleClips();
        Assert.Equal(3, vm.SelectedClipCount);
        Assert.True(vm.AllVisibleClipsSelected);

        // Batch archive + 3s undo
        vm.ArchiveSelectedClips();
        Assert.Empty(vm.VisibleClips);
        Assert.Equal(3, vm.VisibleArchivedClips.Count);
        Assert.True(vm.IsUndoVisible);

        Assert.True(undo.Undo());
        Assert.Equal(3, vm.VisibleClips.Count);
        Assert.Empty(vm.VisibleArchivedClips);

        // Batch delete + 3s undo
        vm.IsClipSelectMode = true;
        vm.ToggleSelectAllVisibleClips();
        vm.DeleteSelectedClips();
        Assert.Empty(vm.VisibleClips);
        Assert.True(vm.IsUndoVisible);

        Assert.True(undo.Undo());
        Assert.Equal(3, vm.VisibleClips.Count);

        // Delete again and let 3s expire -> permanently removed from DB
        vm.IsClipSelectMode = true;
        vm.ToggleSelectAllVisibleClips();
        vm.DeleteSelectedClips();
        undo.AdvanceForTesting(undo.ActiveAction!.CreatedAt.AddSeconds(3.1));
        Assert.Empty(db.GetAllClips());
    }

    [Fact]
    public void FoldedShortTitle_AutoGeneratesAllowsCustomEditAndResetsWhenCleared()
    {
        long id;
        using (var db = new DatabaseService(_tempDir))
        using (var undo = new UndoService(enableUiTimer: false))
        using (var vm = new MainViewModel(db, undo, enableTimers: false))
        {
            var todo = vm.AddTodoFromInput("整理本季度产品规划文档，同步发给设计开发和测试评审")!;
            id = todo.Id;
            Assert.False(todo.HasCustomShortTitle);
            Assert.Equal("整理本季度产品规划文档…", todo.DisplayShortTitle);

            vm.SaveTodoShortTitle(todo, "Q4规划评审");
            Assert.True(todo.HasCustomShortTitle);
            Assert.Equal("Q4规划评审", todo.DisplayShortTitle);
            vm.FlushAllOnExit();
        }

        using (var db2 = new DatabaseService(_tempDir))
        using (var undo2 = new UndoService(enableUiTimer: false))
        using (var vm2 = new MainViewModel(db2, undo2, enableTimers: false))
        {
            var reloaded = vm2.VisibleActiveTodos.Single(t => t.Id == id);
            Assert.Equal("Q4规划评审", reloaded.DisplayShortTitle);

            // Clearing custom short title restores auto-generated summary
            vm2.SaveTodoShortTitle(reloaded, "");
            Assert.False(reloaded.HasCustomShortTitle);
            Assert.Equal("整理本季度产品规划文档…", reloaded.DisplayShortTitle);
        }
    }

    [Fact]
    public void CycleZoomCommand_CyclesThrough90_80_110_100()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        Assert.Equal(1.00, vm.ZoomFactor);
        vm.CycleZoomCommand.Execute(null);
        Assert.Equal(0.90, vm.ZoomFactor);
        vm.CycleZoomCommand.Execute(null);
        Assert.Equal(0.80, vm.ZoomFactor);
        vm.CycleZoomCommand.Execute(null);
        Assert.Equal(1.10, vm.ZoomFactor);
        vm.CycleZoomCommand.Execute(null);
        Assert.Equal(1.00, vm.ZoomFactor);
    }

    [Fact]
    public void DesktopShortcuts_CtrlShiftSelectAndCtrlZUndoAfterToastExpires_AndSettingsAutoExpand()
    {
        using var db = new DatabaseService(_tempDir);
        using var undo = new UndoService(enableUiTimer: false);
        using var vm = new MainViewModel(db, undo, enableTimers: false);

        // Opening settings while collapsed keeps mini-bar collapsed state intact
        vm.IsCollapsed = true;
        vm.IsSettingsOpen = true;
        Assert.True(vm.IsCollapsed);
        Assert.True(vm.IsSettingsOpen);
        vm.IsSettingsOpen = false;
        Assert.True(vm.IsCollapsed);

        vm.AddTodoFromInput("1. 任务A\n2. 任务B\n3. 任务C\n4. 任务D");
        Assert.Equal(4, vm.VisibleActiveTodos.Count);

        // Ctrl+Click toggles single selection
        vm.SelectTodoWithCtrl(vm.VisibleActiveTodos[1]); // 任务B
        Assert.Equal(1, vm.SelectedTodoCount);

        // Shift+Click selects contiguous range [任务B..任务D]
        vm.SelectTodoWithShift(vm.VisibleActiveTodos[3]);
        Assert.Equal(3, vm.SelectedTodoCount);
        Assert.False(vm.VisibleActiveTodos[0].IsSelected);
        Assert.True(vm.VisibleActiveTodos[1].IsSelected);
        Assert.True(vm.VisibleActiveTodos[2].IsSelected);
        Assert.True(vm.VisibleActiveTodos[3].IsSelected);

        // Delete selected 3 todos, let 3s toast expire completely, then Ctrl+Z STILL restores them!
        vm.DeleteSelectedTodos();
        Assert.Single(vm.VisibleActiveTodos);
        undo.AdvanceForTesting(undo.ActiveAction!.CreatedAt.AddSeconds(3.5));
        Assert.False(vm.IsUndoVisible);
        Assert.Single(db.GetAllTodos());

        Assert.True(vm.TryUndoLastAction());
        Assert.Equal(4, vm.VisibleActiveTodos.Count);
        Assert.Equal(4, db.GetAllTodos().Count);

        // Archive single item, let toast expire, then Ctrl+Z restores it too
        var top = vm.VisibleActiveTodos[0];
        vm.ArchiveTodo(top);
        Assert.Equal(3, vm.VisibleActiveTodos.Count);
        undo.AdvanceForTesting(undo.ActiveAction!.CreatedAt.AddSeconds(3.5));
        Assert.True(vm.TryUndoLastAction());
        Assert.Equal(4, vm.VisibleActiveTodos.Count);
    }
}
