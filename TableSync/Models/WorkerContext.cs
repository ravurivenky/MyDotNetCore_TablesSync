using Microsoft.SqlServer.Management.Common;
using Microsoft.SqlServer.Management.Smo;

namespace TableSync.Models
{
    public sealed class WorkerContext : IDisposable
    {
        public ServerConnection Connection { get; }

        public Scripter Scripter { get; }

        public WorkerContext(
            ServerConnection connection,
            Scripter scripter)
        {
            Connection = connection;
            Scripter = scripter;
        }
        public void Dispose()
        {
            try
            {
                Connection.Disconnect();
            }
            catch
            {
                // Ignore disconnect errors during cleanup.
            }
        }
    }
}
