namespace Generalmajor.App;

internal sealed class TestDiskForm(Launch launch) : ToolForm("TestDisk-I", 760, 700, "testdisk")
{
    public Launch Launch => launch;
}
