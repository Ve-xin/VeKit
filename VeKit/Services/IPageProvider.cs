using System.Windows.Controls;

namespace VeKit.Services
{
    public interface IPageProvider
    {
        UserControl GetPage(string pageKey);
    }
}
