using System.Collections.Generic;
using System.Linq;
namespace Bikeshareprototype;
public partial class BikeshareProbeSystem
{
    private List<ProviderLease> Cargo(DistributionTour t) => t.Assets.Distinct().Where(id=>_providerLeases.ContainsKey(id))
        .Select(id=>_providerLeases[id]).Where(l=>l.ServiceState==4&&l.Operation==t.Id).ToList();
}
