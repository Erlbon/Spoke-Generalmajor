namespace Generalmajor.App;

internal sealed class SalvageForm(Launch launch) : ToolForm("Salvage", 760, 700, "unformat")
{
    public Launch Launch => launch;
}
