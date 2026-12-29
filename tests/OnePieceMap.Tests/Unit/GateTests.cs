namespace OnePieceMap.Tests.Unit;

// On purpose, and only for a few minutes: to see that a commit that fails its tests doesn't go online.
public class GateTests
{
    [Fact]
    public void Fails() => Assert.Fail("This version has to be held back.");
}
