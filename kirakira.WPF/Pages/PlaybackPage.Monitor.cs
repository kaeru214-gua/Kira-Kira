using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using kirakira.Core;
using kirakira.WPF.Controls;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        private readonly List<int> order = new();
        private readonly Dictionary<int, DockPanel> tiles = new();
        private int group;

        private void ResetWall()
        {
            foreach (var tile in tiles.Values) Wall.Children.Remove(tile);
            tiles.Clear();

            wallKey = "";
        }


        private void WallPage(object sender, RoutedEventArgs e)
        {
            group += int.Parse((string)((Button)sender).Tag);
            UpdateWall();
        }

        private void UpdateWall()
        {
            if (!monitoring || Recorder == null) return;
            var all = Recorder.Rooms.Where(r => r.Streaming)
                .GroupBy(r => r.RoomConfig.RoomId).ToDictionary(g => g.Key,g => g.First());
            order.RemoveAll(id => !Recorder.Rooms.Any(r => r.RoomConfig.RoomId == id));
            foreach (var id in all.Keys) if (!order.Contains(id)) order.Add(id);
            const int limit = 9;
            int pages = Math.Max(1,(all.Count + limit - 1) / limit);
            group = Math.Max(0,Math.Min(group,pages-1));
            var ids = order.Where(all.ContainsKey).Skip(group * limit).Take(limit).ToList();
            WallPrev.IsEnabled = group > 0;
            WallNext.IsEnabled = group + 1 < pages;
            WallPager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
            StatusOverlay.Text = $"{all.Count} 路在线" + (pages > 1 ? $" · 第 {group+1}/{pages} 组" : "");
            var key = string.Join(",",ids);
            if (key == wallKey) return;
            wallKey = key;
            foreach (var id in tiles.Keys.Except(ids).ToArray())
            {
                Wall.Children.Remove(tiles[id]);
                tiles.Remove(id);

            }
            WallEmpty.Visibility = ids.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Wall.ColumnDefinitions.Count == 0)
            {
                for (int i = 0; i < 12; i++)
                {
                    Wall.ColumnDefinitions.Add(new ColumnDefinition());
                    for (int j = 0; j < 3; j++) Wall.RowDefinitions.Add(new RowDefinition());
                }
                Grid.SetColumnSpan(WallEmpty, 12);
                Grid.SetRowSpan(WallEmpty, 36);
            }
            for (int i=0;i<ids.Count;i++)
            {
                int id = ids[i];
                if (!tiles.TryGetValue(id,out var tile))
                {
                    tile = MakeTile(all[id]);
                    tiles[id] = tile;
                    Wall.Children.Add(tile);
                }
                tile.Children.OfType<NativeLiveWindow>().First().AllowWallDanmaku(ids.Count < limit);
                var cell = MonitorCell(ids.Count, i);
                Grid.SetRow(tile, cell.row);
                Grid.SetColumn(tile, cell.column);
                Grid.SetRowSpan(tile, cell.height);
                Grid.SetColumnSpan(tile, cell.width);
            }
        }

        // A 12 by 36 grid keeps each strip evenly divided.
        private static (int row, int column, int height, int width) MonitorCell(int count, int index)
        {
            if (count <= 2) return (0, index * 6, 36, 12 / count);
            int bottom = count <= 4 ? 0 : count / 2;
            int right = count - bottom - 1;
            int mainWidth = count == 9 ? 9 : 8;
            int mainHeight = bottom == 0 ? 36 : count == 9 ? 28 : bottom == 4 ? 27 : 24;
            if (index == 0) return (0, 0, mainHeight, mainWidth);
            if (index <= right)
            {
                int start = (index - 1) * mainHeight / right;
                return (start, mainWidth, index * mainHeight / right - start, 12 - mainWidth);
            }
            int width = 12 / bottom;
            return (mainHeight, (index - right - 1) * width, 36 - mainHeight, width);
        }

        private DockPanel MakeTile(IRoom room)
        {
            var id = room.RoomConfig.RoomId;
            var tile = new DockPanel { Margin = new Thickness(1), UseLayoutRounding = true, SnapsToDevicePixels = true };
            var player = new NativeLiveWindow(room,true);
            tile.Children.Add(player);
            var surface = player.MonitorSurface;
            var mute = new Button
            {
                Width = 34, Height = 32, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8), Padding = new Thickness(0),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(165,0,0,0)),
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            surface.Children.Add(mute);
            Panel.SetZIndex(mute, 10);
            var icon = new System.Windows.Shapes.Path
            {
                Style = (Style)FindResource("PlayerIcon"),
                Width = 18, Height = 18
            };
            mute.Content = icon;
            bool muted = true;
            void SyncMute()
            {
                mute.ToolTip = muted ? "取消静音" : "静音";
                System.Windows.Automation.AutomationProperties.SetName(mute, (string)mute.ToolTip);
                icon.Data = System.Windows.Media.Geometry.Parse(muted
                    ? "M2,9 H6 L12,4 V20 L6,15 H2 Z M16,9 L22,15 M16,15 L22,9"
                    : "M2,9 H6 L12,4 V20 L6,15 H2 Z M16,8 Q20,12 16,16 M19,5 Q26,12 19,19");
            }
            SyncMute();
            mute.Click += (_,args) =>
            {
                args.Handled = true;
                muted = !muted;
                player.MonitorVolume(muted ? 0 : 55);
                SyncMute();
            };
            Point start = default;
            bool moving = false;
            surface.MouseLeftButtonDown += (_,args) =>
            {
                if (mute.IsMouseOver) return;
                start = surface.PointToScreen(args.GetPosition(surface));
                moving = false;
                surface.CaptureMouse();
                args.Handled = true;
            };
            surface.MouseMove += (_,args) =>
            {
                if (!surface.IsMouseCaptured || args.LeftButton != MouseButtonState.Pressed) return;
                if ((surface.PointToScreen(args.GetPosition(surface))-start).Length < 8) return;
                moving = true;
                surface.Cursor = Cursors.SizeAll;
            };
            surface.LostMouseCapture += (_,__) => surface.Cursor = Cursors.Hand;
            surface.MouseLeftButtonUp += (_,args) =>
            {
                if (!surface.IsMouseCaptured) return;
                var point = surface.PointToScreen(args.GetPosition(surface));
                surface.ReleaseMouseCapture();
                args.Handled = true;
                if (!monitoring) return;
                if (!moving && (point-start).Length < 8)
                {
                    Dispatcher.InvokeAsync(() => { if (monitoring && Recorder?.Rooms.Contains(room) == true) OpenRoom(room); });
                    return;
                }
                foreach (var pair in tiles)
                {
                    if (!pair.Value.IsVisible || !new Rect(pair.Value.RenderSize).Contains(pair.Value.PointFromScreen(point))) continue;
                    int a = order.IndexOf(id), b = order.IndexOf(pair.Key);
                    if (a >= 0 && b >= 0 && a != b)
                    {
                        (order[a],order[b]) = (order[b],order[a]);
                        UpdateWall();
                    }
                    break;
                }
            };
            int quality = 150;
            surface.MouseRightButtonUp += (_,args) =>
            {
                args.Handled = true;
                var menu = new ContextMenu { PlacementTarget = surface };
                if (player.WallDanmakuAllowed)
                {
                    var toggle = new MenuItem { Header = "显示弹幕", IsCheckable = true, IsChecked = player.WallDanmakuRequested };
                    toggle.Click += (_,__) => player.MonitorDanmaku(toggle.IsChecked);
                    menu.Items.Add(toggle);
                }
                var pin = new MenuItem { Header = "移至主画面" };
                pin.Click += (_,__) => { order.Remove(id); order.Insert(0,id); group = 0; UpdateWall(); };
                menu.Items.Add(pin);
                menu.Items.Add(new Separator());
                foreach (var (qn,title) in new[]{(150,"流畅"),(250,"高清"),(400,"蓝光"),(10000,"原画")})
                {
                    var choice = new MenuItem { Header = title, IsChecked = quality == qn };
                    choice.Click += async (_,__) => await player.MonitorQuality(quality = qn);
                    menu.Items.Add(choice);
                }
                menu.IsOpen = true;
            };
            return tile;
        }
    }
}
