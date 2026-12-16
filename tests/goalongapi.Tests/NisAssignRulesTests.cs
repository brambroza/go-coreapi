using goalongapi.Helpers;
using Xunit;

namespace goalongapi.Tests;

/// <summary>กติกาเปลี่ยนผู้รับผิดชอบตั๋ว — งานกำลังทำต้องไม่ถูกรีเซ็ตเมื่อเพิ่ม/ถอด/เปลี่ยนคน</summary>
public class NisAssignRulesTests
{
    [Theory]
    [InlineData("In Progress", "ก", true)]
    [InlineData("Pending", "ก, ข", true)]
    [InlineData("Waiting Close Approval", "ก", true)]
    [InlineData("Open", "ก", false)]
    [InlineData("Scheduled", "ก", false)]
    [InlineData("Closed", "ก", false)]
    [InlineData("In Progress", "-", false)]
    [InlineData("Pending", "-", false)]
    [InlineData("In Progress", null, false)]
    [InlineData(null, "ก", false)]
    public void KeepsProgress_OnlyWhenWorkIsUnderwayWithATeam(string? status, string? assignee, bool expected) =>
        Assert.Equal(expected, NisAssignRules.KeepsProgress(status, assignee));

    [Fact]
    public void Split_TrimsAndDropsPlaceholderAndDuplicates() =>
        Assert.Equal(new[] { "Alice", "Bob" }, NisAssignRules.Split(" Alice ,-, Bob,alice,"));

    [Fact]
    public void Join_EmptyTeam_ReturnsPlaceholder()
    {
        Assert.Equal("-", NisAssignRules.Join(Array.Empty<string>()));
        Assert.Equal("ก, ข", NisAssignRules.Join(new[] { "ก", "ข" }));
    }

    [Theory]
    [InlineData("ก", "ก, ข", "ข", "")]
    [InlineData("ก, ข", "ข", "", "ก")]
    [InlineData("ก", "ข", "ข", "ก")]
    [InlineData("Alice, Bob", "bob, ALICE", "", "")]
    [InlineData("-", "ก", "ก", "")]
    public void Diff_ReturnsAddedAndRemoved(string before, string after, string added, string removed)
    {
        var diff = NisAssignRules.Diff(before, after);
        Assert.Equal(added, string.Join(",", diff.Added));
        Assert.Equal(removed, string.Join(",", diff.Removed));
    }

    [Fact]
    public void ResolveSchedule_KeepsCurrentDatesWhenNotSent()
    {
        var start = new DateTime(2026, 12, 14);
        var end = new DateTime(2026, 12, 18);
        Assert.Equal((start, end), NisAssignRules.ResolveSchedule(null, null, start, end));
    }

    [Fact]
    public void ResolveSchedule_OneSidedChange_NeverInvertsRange()
    {
        var start = new DateTime(2026, 12, 14);
        var end = new DateTime(2026, 12, 18);
        var early = new DateTime(2026, 12, 10);
        var late = new DateTime(2026, 12, 20);
        Assert.Equal((early, early), NisAssignRules.ResolveSchedule(null, early, start, end));
        Assert.Equal((late, late), NisAssignRules.ResolveSchedule(late, null, start, end));
    }
}
