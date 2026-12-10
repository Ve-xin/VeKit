using System;
using System.Threading.Tasks;

namespace VeKit.Services
{
    public sealed class MaaTaskSessionFactory : IMaaTaskSessionFactory
    {
        public async Task<IMaaTaskSession> CreateAsync(IDeviceController controller, string bundlePath)
        {
            if (controller is null) throw new ArgumentNullException(nameof(controller));
            if (controller is not MaaDeviceController maaController)
                throw new ArgumentException("不受支持的设备控制器类型。", nameof(controller));

            return await MaaTaskService.CreateAsync(maaController.NativeController, bundlePath);
        }
    }
}
