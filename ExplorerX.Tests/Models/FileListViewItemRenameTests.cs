using ExplorerX.Tests.Infrastructure;
using Xunit;

namespace ExplorerX.Tests.Models;

public class FileListViewItemRenameTests
{
    [Fact]
    public void 未执行重命名时返回False并保留名称()
    {
        var item = new TestPlainListItem("item", "item");

        Assert.False(item.Rename("item"));
        Assert.False(item.Rename(" "));
        Assert.Equal("item", item.Name);
    }

    [Fact]
    public void 成功重命名时返回True()
    {
        var item = new TestPlainListItem("item", "item");

        Assert.True(item.Rename("renamed"));
        Assert.Equal("renamed", item.Name);
    }
}
