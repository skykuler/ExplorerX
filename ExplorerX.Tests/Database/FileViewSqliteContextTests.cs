using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ExplorerX.Database;
using ExplorerX.Models;
using ExplorerX.Models.Enums;
using Xunit;

namespace ExplorerX.Tests.Database;

/// <summary>
/// <c>FileViewSqliteContext.TryTranslate</c>（private static）的单元测试：
/// 通过反射直接验证"表达式 -> WHERE 子句 + 参数"的翻译结果，不触碰数据库。
/// </summary>
public class TryTranslateTests
{
    private readonly MethodInfo _method = typeof(FileViewSqliteContext).GetMethod(
        "TryTranslate",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("找不到 FileViewSqliteContext.TryTranslate");

    private (bool Ok, string Where, List<(string Name, object Value)> Parameters) Translate(
        Expression<Func<FileView, bool>> expression)
    {
        var args = new object?[] { expression, null, null };
        var ok = (bool)_method.Invoke(null, args)!;
        return (ok, (string)args[1]!, (List<(string Name, object Value)>)args[2]!);
    }

    [Fact]
    public void 等值比较_翻译为主键条件()
    {
        var (ok, where, parameters) = Translate(v => v.FullPath == @"C:\a");
        Assert.True(ok);
        Assert.Equal("FullPath = $p0", where);
        var p = Assert.Single(parameters);
        Assert.Equal("$p0", p.Name);
        Assert.Equal(@"C:\a", p.Value);
    }

    [Fact]
    public void 常量在左_属性在右也能翻译()
    {
        var (ok, where, parameters) = Translate(v => @"C:\b" == v.FullPath);
        Assert.True(ok);
        Assert.Equal("FullPath = $p0", where);
        Assert.Equal(@"C:\b", Assert.Single(parameters).Value);
    }

    [Fact]
    public void 闭包变量会被求值()
    {
        var path = @"C:\closure";
        var (ok, where, parameters) = Translate(v => v.FullPath == path);
        Assert.True(ok);
        Assert.Equal("FullPath = $p0", where);
        Assert.Equal(path, Assert.Single(parameters).Value);
    }

    [Fact]
    public void 枚举比较无法翻译_回退全表扫描_已知限制()
    {
        // C# 把 v.PathType == PathType.Search 编译成 Equal(Convert(PathType, Int32), Convert(...))，
        // TryTranslateBody 只认 MemberExpression 一侧，遇 Convert 节点直接放弃。
        // 当前唯一的调用点是 v.FullPath == path（字符串），因此不影响现有功能，但会静默退化为全表扫描。
        var (ok, where, parameters) = Translate(v => v.PathType == PathType.Search);
        Assert.False(ok);
        Assert.Equal(string.Empty, where);
        Assert.Empty(parameters);
    }

    [Fact]
    public void 布尔值归一化为01()
    {
        var (ok, where, parameters) = Translate(v => v.IsAscending == true);
        Assert.True(ok);
        Assert.Equal("IsAscending = $p0", where);
        Assert.Equal(1, Assert.Single(parameters).Value);

        var (ok2, _, parameters2) = Translate(v => v.IsAscending == false);
        Assert.True(ok2);
        Assert.Equal(0, Assert.Single(parameters2).Value);
    }

    [Fact]
    public void null值归一化为DBNull()
    {
        var (ok, _, parameters) = Translate(v => v.FullPath == null);
        Assert.True(ok);
        Assert.Same(DBNull.Value, Assert.Single(parameters).Value);
    }

    [Fact]
    public void 双条件AndAlso_生成两个参数()
    {
        var (ok, where, parameters) = Translate(v => v.FullPath == @"C:\a" && v.IsAscending == true);
        Assert.True(ok);
        Assert.Equal("FullPath = $p0 AND IsAscending = $p1", where);
        Assert.Equal(2, parameters.Count);
        Assert.Equal("$p0", parameters[0].Name);
        Assert.Equal("$p1", parameters[1].Name);
    }

    [Fact]
    public void 三条件嵌套AndAlso()
    {
        var (ok, where, parameters) = Translate(
            v => v.FullPath == "a" && v.ItemWidth == 100 && v.IsAscending == true);
        Assert.True(ok);
        Assert.Equal("FullPath = $p0 AND ItemWidth = $p1 AND IsAscending = $p2", where);
        Assert.Equal(3, parameters.Count);
    }

    [Fact]
    public void 大于比较不支持_回退全表扫描()
    {
        var (ok, where, parameters) = Translate(v => v.ItemWidth > 100);
        Assert.False(ok);
        Assert.Equal(string.Empty, where);
        Assert.Empty(parameters);
    }

    [Fact]
    public void 不等比较不支持()
    {
        Assert.False(Translate(v => v.FullPath != "a").Ok);
    }

    [Fact]
    public void Contains调用不支持()
    {
        Assert.False(Translate(v => v.FullPath!.Contains("a")).Ok);
    }

    [Fact]
    public void 布尔属性单独作为条件不支持()
    {
        Assert.False(Translate(v => v.IsAscending).Ok);
    }

    [Fact]
    public void 常量谓词不支持()
    {
        Assert.False(Translate(v => true).Ok);
        Assert.False(Translate(v => false).Ok);
    }

    [Fact]
    public void 组合中有一项不支持_整体回退且参数清空()
    {
        var (ok, where, parameters) = Translate(v => v.FullPath == "a" && v.ItemWidth > 1);
        Assert.False(ok);
        Assert.Equal(string.Empty, where);
        Assert.Empty(parameters);
    }

    [Fact]
    public void 右侧引用lambda参数_无法求值回退()
    {
        // v.FullPath 作为右值时无法编译为无参 lambda，TryEvaluate 失败
        Assert.False(Translate(v => v.FullPath == v.FullPath).Ok);
    }

    [Fact]
    public void 非白名单成员不支持()
    {
        // ItemSize 是计算属性，不在 KnownColumns 白名单内
        Assert.False(Translate(v => v.ItemSize == new System.Windows.Size(1, 1)).Ok);
    }
}

public class FileViewSqliteContextCrudTests
{
    private static string NewDatabaseName() => "test_" + Guid.NewGuid().ToString("N") + ".db";

    private static string DatabaseFile(string name) =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "Data", name);

    private static void Cleanup(string name)
    {
        try
        {
            var path = DatabaseFile(name);
            if (System.IO.File.Exists(path))
            {
                System.IO.File.Delete(path);
            }
        }
        catch
        {
            // 清理失败不影响结论
        }
    }

    [Fact]
    public async Task 写入后可按主键查询()
    {
        var name = NewDatabaseName();
        try
        {
            var db = new FileViewSqliteContext(name);
            await db.LoadAsync();

            var view = new FileView
            {
                FullPath = @"C:\demo",
                PathType = PathType.LocalFolder,
                SortBy = DetailListType.FileSize,
                IsAscending = true,
                GroupBy = DetailListType.Type,
                FileViewType = FileViewType.Details,
                ItemWidth = 120.5,
                ItemHeight = 130.5,
                DetailListsData = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }
            };
            db.Add(view);

            var loaded = db.FirstOrDefault(v => v.FullPath == @"C:\demo");
            Assert.NotNull(loaded);
            Assert.Equal(@"C:\demo", loaded!.FullPath);
            Assert.Equal(PathType.LocalFolder, loaded.PathType);
            Assert.Equal(DetailListType.FileSize, loaded.SortBy);
            Assert.True(loaded.IsAscending);
            Assert.Equal(DetailListType.Type, loaded.GroupBy);
            Assert.Equal(FileViewType.Details, loaded.FileViewType);
            Assert.Equal(120.5, loaded.ItemWidth);
            Assert.Equal(130.5, loaded.ItemHeight);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }, loaded.DetailListsData);
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public async Task 更新覆盖同主键记录()
    {
        var name = NewDatabaseName();
        try
        {
            var db = new FileViewSqliteContext(name);
            await db.LoadAsync();
            db.Add(new FileView { FullPath = @"C:\x", SortBy = DetailListType.Name });
            db.Update(new FileView { FullPath = @"C:\x", SortBy = DetailListType.DateCreated, IsAscending = true });

            var loaded = db.FirstOrDefault(v => v.FullPath == @"C:\x");
            Assert.Equal(DetailListType.DateCreated, loaded!.SortBy);
            Assert.True(loaded.IsAscending);
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public async Task 无法翻译的谓词回退内存过滤()
    {
        var name = NewDatabaseName();
        try
        {
            var db = new FileViewSqliteContext(name);
            await db.LoadAsync();
            db.Add(new FileView { FullPath = @"C:\aa", ItemWidth = 10 });
            db.Add(new FileView { FullPath = @"C:\bb", ItemWidth = 20 });

            // ItemWidth > 15 无法翻译成 SQL，走 QueryAll + 内存谓词
            var loaded = db.FirstOrDefault(v => v.ItemWidth > 15);
            Assert.NotNull(loaded);
            Assert.Equal(@"C:\bb", loaded!.FullPath);
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public async Task 查询不存在的键返回null()
    {
        var name = NewDatabaseName();
        try
        {
            var db = new FileViewSqliteContext(name);
            await db.LoadAsync();
            Assert.Null(db.FirstOrDefault(v => v.FullPath == @"C:\none"));
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public async Task 空库查询返回null()
    {
        var name = NewDatabaseName();
        try
        {
            var db = new FileViewSqliteContext(name);
            // 不调用 LoadAsync 直接查询：表不存在会抛异常，说明必须先建表
            await Assert.ThrowsAnyAsync<Exception>(() => Task.FromResult(db.FirstOrDefault(v => v.FullPath == "a")));
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public async Task 旧数据库自动补充分组列且保留原记录()
    {
        var name = NewDatabaseName();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DatabaseFile(name))!);
            using (var connection = new SqliteConnection($"Data Source={DatabaseFile(name)}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE FolderViewDbSet (FullPath TEXT PRIMARY KEY, PathType INTEGER, SortBy INTEGER,
                    IsAscending INTEGER, FileViewType INTEGER, ItemWidth REAL, ItemHeight REAL, DetailListsData BLOB);
                    INSERT INTO FolderViewDbSet VALUES ('C:\old', 2, 9, 1, 0, 120, 130, NULL);
                    """;
                command.ExecuteNonQuery();
            }

            var db = new FileViewSqliteContext(name);
            await db.LoadAsync();
            var old = db.FirstOrDefault(v => v.FullPath == @"C:\old");
            Assert.NotNull(old);
            Assert.Null(old!.GroupBy);
            Assert.Equal(PathType.LocalFolder, old.PathType);
            old.GroupBy = DetailListType.Name;
            db.Update(old);
            Assert.Equal(DetailListType.Name, db.FirstOrDefault(v => v.FullPath == @"C:\old")!.GroupBy);
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public async Task 重复LoadAsync幂等()
    {
        var name = NewDatabaseName();
        try
        {
            var db = new FileViewSqliteContext(name);
            await db.LoadAsync();
            await db.LoadAsync();
            db.Add(new FileView { FullPath = @"C:\ok" });
            Assert.NotNull(db.FirstOrDefault(v => v.FullPath == @"C:\ok"));
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public async Task RemoveAllExcept只保留指定路径()
    {
        var name = NewDatabaseName();
        try
        {
            var db = new FileViewSqliteContext(name);
            await db.LoadAsync();
            db.Add(new FileView { FullPath = FileView.GlobalDefaultPath });
            db.Add(new FileView { FullPath = @"C:\a" });
            db.Add(new FileView { FullPath = @"C:\b" });

            db.RemoveAllExcept(FileView.GlobalDefaultPath);

            Assert.NotNull(db.FirstOrDefault(v => v.FullPath == FileView.GlobalDefaultPath));
            Assert.Null(db.FirstOrDefault(v => v.FullPath == @"C:\a"));
            Assert.Null(db.FirstOrDefault(v => v.FullPath == @"C:\b"));
        }
        finally
        {
            Cleanup(name);
        }
    }

    [Fact]
    public void Save与SaveAsync为无操作()
    {
        var db = new FileViewSqliteContext(NewDatabaseName());
        db.Save();
        Assert.True(db.SaveAsync().IsCompletedSuccessfully);
    }
}
