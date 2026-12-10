using System.Threading.Tasks;

namespace VeKit.Services
{
    public interface IMaaTaskSessionFactory
    {
        Task<IMaaTaskSession> CreateAsync(IDeviceController controller, string bundlePath);
    }
}
