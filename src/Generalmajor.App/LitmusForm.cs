namespace Generalmajor.App;

internal sealed class LitmusForm(Launch launch) : ToolForm("Litmus", 760, 700, "fakecheck")
{
    public Launch Launch => launch;
}
