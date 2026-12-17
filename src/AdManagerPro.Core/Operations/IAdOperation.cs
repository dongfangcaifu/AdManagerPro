using System.DirectoryServices.Protocols;
using System.Threading;
using System.Threading.Tasks;

namespace AdManagerPro.Core.Operations;

public interface IAdOperation
{
    string Name { get; }
    Task<OperationResult> ExecuteAsync(LdapConnection conn, OperationRequest req, bool simulate, CancellationToken ct);
}