using XBVault.ViewModels;

namespace XBVault.Tests;

public class UsbPermissionViewModelTests
{
    [Theory]
    [InlineData("Successfully processed 12 files; Failed processing 0 files", false)]
    [InlineData("Successfully processed 0 files; Failed processing 1 files", true)]
    [InlineData("Successfully processed 5 files; Failed processing 42 files", true)]
    [InlineData("No failure line present", false)]
    public void BlockFailed_HandlesLeadingSpaceBeforeFailureCount(string block, bool expected)
    {
        // Regression test: previously failed to TrimStart() after "Failed processing",
        // causing TakeWhile(char.IsDigit) to stop at the space and always return false.
        Assert.Equal(expected, UsbPermissionViewModel.BlockFailed(block));
    }

    [Fact]
    public void ParseIcaclsOutput_AllSucceeded_ReturnsOk()
    {
        var output = """
            ===TARGET:ROOT===
            Successfully processed 1 files; Failed processing 0 files
            ===TARGET:0===
            Successfully processed 50 files; Failed processing 0 files
            ===TARGET:1===
            Successfully processed 10 files; Failed processing 0 files
            """;

        var (ok, message) = UsbPermissionViewModel.ParseIcaclsOutput(output, "E:", [@"E:\Games", @"E:\Saves"]);

        Assert.True(ok);
        Assert.Null(message);
    }

    [Fact]
    public void ParseIcaclsOutput_RootAndSubfolderFailures_ReportsTargetNamesAndReason()
    {
        var output = """
            ===TARGET:ROOT===
            E:\: Access is denied.
            Successfully processed 0 files; Failed processing 1 files
            ===TARGET:0===
            Successfully processed 10 files; Failed processing 0 files
            ===TARGET:1===
            E:\System Volume Information: Access is denied.
            Successfully processed 0 files; Failed processing 3 files
            """;

        var (ok, message) = UsbPermissionViewModel.ParseIcaclsOutput(
            output, "E:", [@"E:\Games", @"E:\System Volume Information"]);

        Assert.False(ok);
        Assert.NotNull(message);
        Assert.Contains("Root (E:\\", message);
        Assert.Contains("System Volume Information: Access is denied", message);
        Assert.DoesNotContain("Games", message);
    }

    [Fact]
    public void ExtractBlock_AndBlockReason_ExtractExpectedSubstrings()
    {
        var output = "===TARGET:ROOT===\r\nroot body\r\n===TARGET:0===\r\nAccess is DENIED";

        Assert.Contains("root body", UsbPermissionViewModel.ExtractBlock(output, "===TARGET:ROOT==="));
        Assert.Null(UsbPermissionViewModel.ExtractBlock(output, "===TARGET:99==="));
        Assert.Equal("Access is denied", UsbPermissionViewModel.BlockReason("Error: Access is DENIED"));
        Assert.Null(UsbPermissionViewModel.BlockReason("Some other error"));
    }

    [Fact]
    public void WizardNavigation_AndCloseCancelCommands()
    {
        var vm = new UsbPermissionViewModel();
        var closeCount = 0;
        vm.CloseAction = () => closeCount++;

        Assert.Equal(0, vm.CurrentStep);
        Assert.True(vm.IsWelcomeStep);
        Assert.False(vm.CanGoBack);
        Assert.True(vm.CanGoNext);

        vm.GoNextCommand.Execute(null);
        Assert.Equal(1, vm.CurrentStep);
        Assert.True(vm.IsFormatStep);
        Assert.True(vm.CanGoBack);

        vm.GoBackCommand.Execute(null);
        Assert.Equal(0, vm.CurrentStep);

        vm.CloseCommand.Execute(null);
        vm.CancelCommand.Execute(null);
        Assert.Equal(2, closeCount);
    }
}
