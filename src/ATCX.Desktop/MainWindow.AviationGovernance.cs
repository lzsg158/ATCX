using ATCX.Core.Airports;

namespace ATCX.Desktop;

public partial class MainWindow
{
    /// <summary>
    /// A trusted simulator host can inject a catalog with an independent review source.
    /// Never create approval from UI fields, a user-selected package, or a checksum alone.
    /// With no catalog there are no enabled airport geometry packages in a regular install.
    /// </summary>
    public void RegisterAviationCatalog(AviationDataCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        RegisterGroundDeployment(new GroundDeployment(catalog.IsGroundCurrent));
    }
}
