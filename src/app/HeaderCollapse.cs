using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace BongoChat
{
    public sealed partial class ChatWindow
    {
        private bool headerCollapsed;
        private Button headerToggle;
        private readonly string headerPreferencePath = AppStorage.PathFor("header-layout.txt");

        private bool ReadHeaderPreference()
        {
            try { return !File.Exists(headerPreferencePath) || File.ReadAllText(headerPreferencePath).Trim() != "expanded"; }
            catch { return true; }
        }
        private void InitializeHeaderCollapse(Grid root)
        {
            headerToggle = (Button)root.FindName("HeaderToggle");
            headerToggle.Click += delegate
            {
                headerCollapsed = !headerCollapsed;
                RefreshHeaderCollapse();
                try { File.WriteAllText(headerPreferencePath, headerCollapsed ? "collapsed" : "expanded", new UTF8Encoding(false)); }
                catch { sendNotice = "상단 설정은 바뀌었지만 접기 상태를 저장하지 못했어요."; RefreshComposer(); }
            };
            RefreshHeaderCollapse();
        }
        private void RefreshHeaderCollapse()
        {
            if (headerToggle == null) return;
            foreach (string name in new[] { "HeaderSettings", "HeaderIcon", "HeaderBrand", "RoomInfo" })
                ((UIElement)rootGrid.FindName(name)).Visibility = headerCollapsed ? Visibility.Collapsed : Visibility.Visible;
            roomTitle.FontSize = headerCollapsed ? 14 : 18;
            headerToggle.Content = L(headerCollapsed ? "설정 펼치기 ▾" : "설정 접기 ▴");
            headerToggle.ToolTip = L(headerCollapsed ? "상단 설정을 펼칩니다" : "상단 설정을 접어 대화를 넓게 봅니다");
            System.Windows.Automation.AutomationProperties.SetName(headerToggle,
                L(headerCollapsed ? "설정 펼치기 ▾" : "설정 접기 ▴"));
            RefreshMinimumHeight();
        }
    }
}
