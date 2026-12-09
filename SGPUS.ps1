#region STA Guard: WPF requires a Single-Threaded Apartment. PowerShell 5.1 console defaults to MTA.
if ($Host.Runspace.ApartmentState -ne 'STA') {
    Start-Process -FilePath "powershell.exe" -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-STA', '-File', "`"$PSCommandPath`"")
    exit
}
#endregion

Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Drawing

# Setup Log Path (with simple rotation)
$LogFile = Join-Path $PSScriptRoot "SmartGPUSwitcher.log"
if (Test-Path -LiteralPath $LogFile) {
    if ((Get-Item -LiteralPath $LogFile).Length -gt 512KB) {
        Remove-Item -LiteralPath $LogFile -Force
        New-Item -Path $LogFile -ItemType File -Force | Out-Null
    }
}
function Write-SmartLog {
    param ([string]$Message, [string]$Level = "INFO")
    $timeStamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    "[$timeStamp] [$Level] $Message" | Out-File -FilePath $LogFile -Append -Encoding UTF8
}

"--- Log Started: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ---" | Out-File -FilePath $LogFile -Force -Encoding UTF8
Write-SmartLog "Host=$($Host.Name) PSVersion=$($PSVersionTable.PSVersion) Apartment=$($Host.Runspace.ApartmentState) OS=$([Environment]::OSVersion.VersionString)"

#region Win32 Icon Extractor + INotifyPropertyChanged item model
$NativeCode = @'
using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace Sgs.V4 {
public class ShellIcon {
    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    public static extern IntPtr ExtractAssociatedIcon(IntPtr hInst, string lpIconPath, ref ushort lpiIcon);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    public static BitmapSource GetIcon(string filePath) {
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath)) return null;
        ushort index = 0;
        IntPtr hIcon = ExtractAssociatedIcon(IntPtr.Zero, filePath, ref index);
        if (hIcon == IntPtr.Zero) return null;
        try {
            using (Icon ico = Icon.FromHandle(hIcon)) {
                using (Bitmap bmp = ico.ToBitmap()) {
                    IntPtr hBitmap = bmp.GetHbitmap();
                    try {
                        BitmapSource src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                            hBitmap, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    } finally {
                        DeleteObject(hBitmap);
                    }
                }
            }
        } finally {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);
}

public class GpuItem : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    public const string SchemaVersion = "4";

    private BitmapSource _appIcon;
    public BitmapSource AppIcon {
        get { return _appIcon; }
        set {
            if (!object.ReferenceEquals(_appIcon, value)) {
                _appIcon = value;
                if (PropertyChanged != null) {
                    PropertyChanged(this, new PropertyChangedEventArgs("AppIcon"));
                }
            }
        }
    }

    private BitmapSource _coverImage;
    public BitmapSource CoverImage {
        get { return _coverImage; }
        set {
            if (!object.ReferenceEquals(_coverImage, value)) {
                _coverImage = value;
                if (PropertyChanged != null) {
                    PropertyChanged(this, new PropertyChangedEventArgs("CoverImage"));
                    PropertyChanged(this, new PropertyChangedEventArgs("CoverVisibility"));
                    PropertyChanged(this, new PropertyChangedEventArgs("CoverFallbackVisibility"));
                }
            }
        }
    }
    public string CoverVisibility {
        get { return _coverImage != null ? "Visible" : "Collapsed"; }
    }
    public string CoverFallbackVisibility {
        get { return _coverImage != null ? "Collapsed" : "Visible"; }
    }

    private BitmapSource _gameIcon;
    public BitmapSource GameIcon {
        get { return _gameIcon; }
        set {
            if (!object.ReferenceEquals(_gameIcon, value)) {
                _gameIcon = value;
                if (PropertyChanged != null) {
                    PropertyChanged(this, new PropertyChangedEventArgs("GameIcon"));
                    PropertyChanged(this, new PropertyChangedEventArgs("GameIconVisibility"));
                    PropertyChanged(this, new PropertyChangedEventArgs("AppIconVisibility"));
                }
            }
        }
    }
    public string GameIconVisibility {
        get { return _gameIcon != null ? "Visible" : "Collapsed"; }
    }

    public string AppIconVisibility {
        get { return _gameIcon != null ? "Collapsed" : "Visible"; }
    }

    public string SgdbTitle { get; set; }

    // NOTE: These must be PROPERTIES, not fields - WPF data binding cannot bind to
    // public fields, which would render all list/card text empty.
    public string Path { get; set; }
    public string Executable { get; set; }
    public string DisplayName { get; set; }
    public string RootFolder { get; set; }
    public string Category { get; set; }
    public string PreferenceText { get; set; }
    public string BadgeColor { get; set; }
    public string GroupKey { get; set; }
    public string GroupColor { get; set; }
    public string CustomOverrideVisibility { get; set; }
    public string RawValue { get; set; }
    public string Hive { get; set; }
    public int PreferenceIndex { get; set; }
    public bool CustomOverride { get; set; }
}
} // namespace Sgs.V4
'@

$script:ExtractorReady = $false
try {
    Add-Type -TypeDefinition $NativeCode -ReferencedAssemblies @('System.Drawing', 'PresentationCore', 'WindowsBase')
    $script:ExtractorReady = $true
    Write-SmartLog "Native code compiled successfully (GpuItem schema v$([Sgs.V4.GpuItem]::SchemaVersion))."
    if (-not ([type]::GetType('Sgs.V4.ShellIcon') -and [type]::GetType('Sgs.V4.GpuItem'))) {
        Write-SmartLog "Compile reported success but types not resolvable." "WARN"
    }
} catch {
    Write-SmartLog "Native code compilation failed: $_" "ERROR"
}
#endregion

#region Category Detector
function Get-AppCategory {
    param ([string]$path, [string]$exe)

    $gameKeywords = @(
        'steamapps', 'steam', 'common', 'epic games', 'gog games', 'ubisoft', 'ea games',
        'origin games', 'xboxgames', 'xbox', 'gamepass', 'riot games', 'battlenet', 'battle.net',
        'game', 'games', 'gaming', 'unrealengine', 'unity', 'cyberpunk', 'assassinscreed', 'witcher',
        'mortal kombat', 'heroic', 'playnite', 'lutris'
    )

    $exeLower = $exe.ToLower()
    $pathLower = $path.ToLower()

    foreach ($kw in $gameKeywords) {
        if ($pathLower.Contains($kw) -or $exeLower.Contains($kw)) {
            return "Game"
        }
    }
    return "App"
}
#endregion

#region Game-root resolver & group colors
$script:NoiseFolderNames = @{}
'x64','x86','win64','win32','winxd','winxp','host64','retail','retails','retail64','retailx64','binaries','binaries64','binaries_x64','binariesx64','bin','bins','bin64','bin_win64','binaries_win64','exec','executables','data','datas','gamedata','content','contents','assets','asset','engine','enginev2','common','commonfiles','redist','redistributables','redistribution','tools','tool','sdk','plugins','plugin','mods','localization','localisations','locales','locale','launcher','launchers','running','temporary','temp','tmp','crashreporter','crashreporters','support','supportfiles','resources','resource' |
    ForEach-Object { $script:NoiseFolderNames[$_.ToLower()] = $true }

$script:GroupPalette = @(
    '#1E4E79', '#6B2E6B', '#2E6B2E', '#6B5A2E', '#4E2E6B', '#6B2E4E',
    '#2E6B5A', '#3A5F6B', '#6B4E2E', '#2E4E6B', '#5A6B2E', '#6B3A2E',
    '#33556B', '#6B3355', '#556B33', '#4E6B6B'
)

function Resolve-GameRoot {
    param([string]$path, [string]$FallbackName = $path)
    $leaf = $null
    $dir = $null
    try { $leaf = [System.IO.Path]::GetFileName($path) } catch {}
    try { $dir  = [System.IO.Path]::GetDirectoryName($path) } catch {}

    $isDir = $false
    if (Test-Path -LiteralPath $path -PathType Container -ErrorAction SilentlyContinue) { $isDir = $true }

    if ($isDir) {
        $dir = $path
        $leaf = [System.IO.Path]::GetFileName($path)
    } elseif ([string]::IsNullOrWhiteSpace($dir)) {
        $dir = $path
    }

    $current = $dir
    for ($i = 0; $i -lt 12; $i++) {
        $parent = $null
        try { $parent = [System.IO.Path]::GetDirectoryName($current) } catch {}
        $folder = [System.IO.Path]::GetFileName($current)
        $isDriveRoot = ([string]::IsNullOrEmpty($parent) -or $parent -eq $current)
        if ($isDriveRoot) {
            $name = if ([string]::IsNullOrWhiteSpace($folder)) { [System.IO.Path]::GetFileNameWithoutExtension($FallbackName) } else { $folder }
            if ([string]::IsNullOrWhiteSpace($name)) { $name = $FallbackName }
            return [PSCustomObject]@{ Key = $current; Name = $name }
        }
        $isNoise = $folder -and $script:NoiseFolderNames.ContainsKey($folder.ToLower())
        if (-not $isNoise) { return [PSCustomObject]@{ Key = $current; Name = $folder } }
        $current = $parent
    }
    $folder = [System.IO.Path]::GetFileName($current)
    $name = if ([string]::IsNullOrWhiteSpace($folder)) { [System.IO.Path]::GetFileNameWithoutExtension($FallbackName) } else { $folder }
    if ([string]::IsNullOrWhiteSpace($name)) { $name = $FallbackName }
    return [PSCustomObject]@{ Key = $current; Name = $name }
}

function Get-GroupColor {
    param([string]$key)
    if ([string]::IsNullOrWhiteSpace($key)) { return '#475569' }
    $hash = 0
    foreach ($ch in $key.ToLowerInvariant().ToCharArray()) { $hash = ($hash * 31 + [int][char]$ch) % 2147483647 }
    $idx = [Math]::Abs($hash) % $script:GroupPalette.Count
    return $script:GroupPalette[$idx]
}

function Get-NormalizedName {
    param([string]$s)
    if ([string]::IsNullOrWhiteSpace($s)) { return '' }
    return ([string]$s -replace '[^a-zA-Z0-9]', '').ToLowerInvariant()
}

function Get-ExeRank {
    param($item)
    $base = ''
    try { $base = [System.IO.Path]::GetFileNameWithoutExtension([string]$item.Path) } catch {}
    $dir = ''
    try { $dir = [System.IO.Path]::GetDirectoryName([string]$item.Path) } catch {}
    $groupName = ''
    try { $groupName = [System.IO.Path]::GetFileName([string]$item.GroupKey) } catch {}
    if ((Get-NormalizedName -s $base) -eq (Get-NormalizedName -s $groupName)) { return 0 }
    if ([string]::IsNullOrWhiteSpace($dir) -or [string]::IsNullOrWhiteSpace([string]$item.GroupKey)) { return 2 }
    if ($dir -ieq [string]$item.GroupKey) { return 1 }
    return 2
}

function Sort-GPUItems {
    param([System.Collections.IEnumerable]$Items)
    return @($Items | Sort-Object -Property @{ Expression = {
        $k = [string]$_.GroupKey
        if ([string]::IsNullOrWhiteSpace($k)) { $k = [string]$_.Path }
        $k.ToLowerInvariant()
    }}, @{ Expression = { Get-ExeRank -item $_ } }, @{ Expression = { [bool]$_.CustomOverride } }, @{ Expression = { ([string]$_.Executable).ToLowerInvariant() } })
}
#endregion

#region XAML UI
[xml]$xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Smart GPU Switcher" Height="780" Width="1020"
        WindowStartupLocation="CenterScreen" Background="#0F172A" FontFamily="Segoe UI Variable Display, Segoe UI">

    <Window.Resources>
        <SolidColorBrush x:Key="BgDark" Color="#0F172A"/>
        <SolidColorBrush x:Key="CardBg" Color="#1E293B"/>
        <SolidColorBrush x:Key="CardBorder" Color="#334155"/>
        <SolidColorBrush x:Key="AccentBlue" Color="#3B82F6"/>
        <SolidColorBrush x:Key="AccentBlueHover" Color="#2563EB"/>
        <SolidColorBrush x:Key="TextPrimary" Color="#F8FAFC"/>
        <SolidColorBrush x:Key="TextMuted" Color="#94A3B8"/>
        <SolidColorBrush x:Key="InputBg" Color="#0F172A"/>

        <!-- Dark ScrollBar (fully retemplated so it matches the theme instead of the default light chrome) -->
        <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="10"/>
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ScrollBar">
                        <Grid Background="Transparent">
                            <Track x:Name="PART_Track" IsDirectionReversed="True">
                                <Track.Thumb>
                                    <Thumb>
                                        <Thumb.Template>
                                            <ControlTemplate TargetType="Thumb">
                                                <Border x:Name="thumbBorder" Background="#475569" CornerRadius="4" Margin="1"/>
                                                <ControlTemplate.Triggers>
                                                    <Trigger Property="IsMouseOver" Value="True">
                                                        <Setter TargetName="thumbBorder" Property="Background" Value="#5B6B81"/>
                                                    </Trigger>
                                                </ControlTemplate.Triggers>
                                            </ControlTemplate>
                                        </Thumb.Template>
                                    </Thumb>
                                </Track.Thumb>
                                <Track.IncreaseRepeatButton>
                                    <RepeatButton Opacity="0" Focusable="False" Command="ScrollBar.PageDownCommand"/>
                                </Track.IncreaseRepeatButton>
                                <Track.DecreaseRepeatButton>
                                    <RepeatButton Opacity="0" Focusable="False" Command="ScrollBar.PageUpCommand"/>
                                </Track.DecreaseRepeatButton>
                            </Track>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property="Orientation" Value="Horizontal">
                                <Setter TargetName="PART_Track" Property="IsDirectionReversed" Value="False"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
            <Style.Triggers>
                <Trigger Property="Orientation" Value="Horizontal">
                    <Setter Property="Height" Value="10"/>
                    <Setter Property="Width" Value="Auto"/>
                </Trigger>
            </Style.Triggers>
        </Style>

        <!-- Dark CheckBox (default theme draws a bright white box on dark cards) -->
        <Style TargetType="CheckBox">
            <Setter Property="Foreground" Value="#CBD5E1"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="CheckBox">
                        <StackPanel Orientation="Horizontal" Background="Transparent">
                            <Border x:Name="box" Width="16" Height="16" CornerRadius="4"
                                    Background="#0F172A" BorderBrush="#475569" BorderThickness="1"
                                    VerticalAlignment="Center" Margin="0,0,8,0">
                                <Path x:Name="checkMark" Data="M 0 4 L 3.5 7.5 L 9 1"
                                      Stroke="#FFFFFF" StrokeThickness="1.8" StrokeStartLineCap="Round"
                                      StrokeEndLineCap="Round" Visibility="Collapsed"
                                      HorizontalAlignment="Center" VerticalAlignment="Center"/>
                            </Border>
                            <ContentPresenter VerticalAlignment="Center"/>
                        </StackPanel>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="box" Property="BorderBrush" Value="#3B82F6"/>
                            </Trigger>
                            <Trigger Property="IsChecked" Value="True">
                                <Setter TargetName="box" Property="Background" Value="#3B82F6"/>
                                <Setter TargetName="box" Property="BorderBrush" Value="#3B82F6"/>
                                <Setter TargetName="checkMark" Property="Visibility" Value="Visible"/>
                            </Trigger>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter Property="Cursor" Value="Arrow"/>
                                <Setter TargetName="box" Property="BorderBrush" Value="#334155"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Rounded Button Style -->
        <Style TargetType="Button">
            <Setter Property="Background" Value="#1E293B"/>
            <Setter Property="Foreground" Value="#F8FAFC"/>
            <Setter Property="BorderBrush" Value="#334155"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Padding" Value="14,6"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="border" Background="{TemplateBinding Background}"
                                BorderBrush="{TemplateBinding BorderBrush}"
                                BorderThickness="{TemplateBinding BorderThickness}"
                                CornerRadius="6" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="border" Property="Background" Value="#334155"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Primary Action Button Style -->
        <Style x:Key="PrimaryButton" TargetType="Button">
            <Setter Property="Background" Value="#3B82F6"/>
            <Setter Property="Foreground" Value="#FFFFFF"/>
            <Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Padding" Value="16,8"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="border" Background="{TemplateBinding Background}" CornerRadius="6" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="border" Property="Background" Value="#2563EB"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Dark ComboBox (custom template + styled items for full dark-theme parity) -->
        <Style x:Key="ModernComboBox" TargetType="ComboBox">
            <Setter Property="Foreground" Value="#F8FAFC"/>
            <Setter Property="Background" Value="#0F172A"/>
            <Setter Property="BorderBrush" Value="#334155"/>
            <Setter Property="Height" Value="36"/>
            <Setter Property="VerticalContentAlignment" Value="Center"/>
            <Setter Property="ScrollViewer.CanContentScroll" Value="True"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ComboBox">
                        <Grid>
                            <Border x:Name="bdr" Background="{TemplateBinding Background}"
                                    BorderBrush="{TemplateBinding BorderBrush}"
                                    BorderThickness="1" CornerRadius="6">
                                <Grid>
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width="*"/>
                                        <ColumnDefinition Width="Auto"/>
                                    </Grid.ColumnDefinitions>
                                    <ContentPresenter x:Name="contentPresenter" Margin="10,0" VerticalAlignment="Center"
                                        Content="{TemplateBinding SelectionBoxItem}"
                                        ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                        IsHitTestVisible="False"/>
                                    <Path Grid.Column="1" Data="M 0 0 L 4 4 L 8 0 Z" Fill="#94A3B8" Width="8" Height="8"
                                        Stretch="Fill" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,0,10,0"/>
                                </Grid>
                            </Border>
                            <ToggleButton Focusable="False" ClickMode="Press"
                                IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                                <ToggleButton.Template>
                                    <ControlTemplate TargetType="ToggleButton">
                                        <Border Background="Transparent"/>
                                    </ControlTemplate>
                                </ToggleButton.Template>
                            </ToggleButton>
                            <Popup x:Name="PART_Popup" AllowsTransparency="True" Placement="Bottom"
                                IsOpen="{TemplateBinding IsDropDownOpen}" PopupAnimation="Slide">
                                <Border Background="#1E293B" BorderBrush="#334155" BorderThickness="1"
                                        CornerRadius="6" MinWidth="{TemplateBinding ActualWidth}" Margin="0,3,0,0"
                                        Padding="0,4">
                                    <ScrollViewer MaxHeight="240" Background="Transparent"
                                        VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
                                        <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Contained"/>
                                    </ScrollViewer>
                                </Border>
                            </Popup>
                        </Grid>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="bdr" Property="BorderBrush" Value="#475569"/>
                            </Trigger>
                            <Trigger Property="IsKeyboardFocusWithin" Value="True">
                                <Setter TargetName="bdr" Property="BorderBrush" Value="#3B82F6"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style TargetType="ComboBoxItem">
            <Setter Property="Background" Value="#1E293B"/>
            <Setter Property="Foreground" Value="#F8FAFC"/>
            <Setter Property="Padding" Value="10,7"/>
            <Style.Triggers>
                <Trigger Property="IsHighlighted" Value="True">
                    <Setter Property="Background" Value="#3B82F6"/>
                    <Setter Property="Foreground" Value="#FFFFFF"/>
                </Trigger>
                <Trigger Property="IsSelected" Value="True">
                    <Setter Property="FontWeight" Value="SemiBold"/>
                </Trigger>
            </Style.Triggers>
        </Style>

        <!-- Modern DataGrid Style -->
        <Style TargetType="DataGrid">
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Foreground" Value="#F8FAFC"/>
            <Setter Property="HorizontalGridLinesBrush" Value="#334155"/>
            <Setter Property="VerticalGridLinesBrush" Value="Transparent"/>
        </Style>

        <Style TargetType="DataGridColumnHeader">
            <Setter Property="Background" Value="#0F172A"/>
            <Setter Property="Foreground" Value="#94A3B8"/>
            <Setter Property="Padding" Value="12,10"/>
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="BorderThickness" Value="0,0,0,1"/>
            <Setter Property="BorderBrush" Value="#334155"/>
        </Style>

        <Style TargetType="DataGridRow">
            <Setter Property="Margin" Value="0,2"/>
            <Setter Property="Background" Value="{Binding GroupColor}"/>
            <Setter Property="Foreground" Value="#F8FAFC"/>
            <Style.Triggers>
                <Trigger Property="IsSelected" Value="True">
                    <Setter Property="Background" Value="#1D4ED8"/>
                    <Setter Property="Foreground" Value="#FFFFFF"/>
                </Trigger>
            </Style.Triggers>
        </Style>

        <!-- Indeterminate loading spinner ring (rotating arc, no external libs) -->
        <Style x:Key="SpinnerRing" TargetType="ContentControl">
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="ContentControl">
                        <Grid Width="{TemplateBinding Width}" Height="{TemplateBinding Height}" RenderOptions.EdgeMode="Aliased">
                            <Path x:Name="arc" Stroke="#3B82F6" StrokeThickness="2.5"
                                  StrokeStartLineCap="Round" StrokeEndLineCap="Round"
                                  Data="M 9,2 A 7,7 0 0 1 16,9"
                                  RenderTransformOrigin="0.5,0.5" SnapsToDevicePixels="True">
                                <Path.RenderTransform>
                                    <RotateTransform x:Name="rot"/>
                                </Path.RenderTransform>
                            </Path>
                            <Grid.Triggers>
                                <EventTrigger RoutedEvent="FrameworkElement.Loaded">
                                    <BeginStoryboard>
                                        <Storyboard>
                                            <DoubleAnimation Storyboard.TargetName="rot" Storyboard.TargetProperty="Angle"
                                                             From="0" To="360" Duration="0:0:0.9" RepeatBehavior="Forever"/>
                                        </Storyboard>
                                    </BeginStoryboard>
                                </EventTrigger>
                            </Grid.Triggers>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <Grid x:Name="MainRoot" AllowDrop="True" Margin="28">
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
            <RowDefinition Height="Auto"/>
        </Grid.RowDefinitions>

        <!-- Header Panel -->
        <Grid Grid.Row="0" Margin="0,0,0,20">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="Auto"/>
                <ColumnDefinition Width="Auto"/>
            </Grid.ColumnDefinitions>

            <StackPanel Grid.Column="0" HorizontalAlignment="Left">
                <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                    <Border Width="12" Height="12" CornerRadius="6" Background="#3B82F6" Margin="0,0,10,0"/>
                    <TextBlock Text="Smart GPU Switcher" FontSize="24" FontWeight="Bold" Foreground="#F8FAFC"/>
                </StackPanel>
                <TextBlock Text="Configure per-application GPU routing and directory inheritance policies" FontSize="13" Foreground="#94A3B8" Margin="22,4,0,0"/>
            </StackPanel>

            <!-- Search / Filter Bar -->
            <Grid Grid.Column="1" Width="300" Margin="0,0,14,0" VerticalAlignment="Center">
                <TextBox x:Name="TxtSearch" Height="34" VerticalContentAlignment="Center" Padding="10,0"
                         Background="#1E293B" Foreground="#F8FAFC" BorderBrush="#334155" SelectionBrush="#3B82F6"/>
                <TextBlock x:Name="TxtSearchPlaceholder" Text="Search applications..." Foreground="#64748B"
                           FontSize="12" VerticalAlignment="Center" Margin="12,0,0,0" IsHitTestVisible="False"/>
            </Grid>

            <StackPanel Grid.Column="2" Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center">
                <!-- SteamGridDB sync status (spinner + counter) -->
                <Border x:Name="SgdbStatus" HorizontalAlignment="Right" VerticalAlignment="Center"
                        Background="#1E293B" BorderBrush="#3B82F6" BorderThickness="1" CornerRadius="8"
                        Padding="10,3" Margin="0,0,10,0" Visibility="Collapsed">
                    <StackPanel Orientation="Horizontal" VerticalAlignment="Center">
                        <ContentControl Style="{StaticResource SpinnerRing}" Width="16" Height="16" VerticalAlignment="Center" Margin="0,0,8,0"/>
                        <TextBlock x:Name="SgdbStatusText" Text="Fetching artwork..." FontSize="12" Foreground="#CBD5E1" VerticalAlignment="Center" FontWeight="SemiBold"/>
                    </StackPanel>
                </Border>

                <!-- Layout View Switcher -->
                <Border HorizontalAlignment="Right" VerticalAlignment="Center" Background="#1E293B"
                        BorderBrush="#334155" BorderThickness="1" CornerRadius="8" Padding="3">
                    <StackPanel Orientation="Horizontal">
                        <Button x:Name="BtnViewList" Content="List View" Width="80" Height="30" Margin="0,0,2,0" FontWeight="SemiBold"/>
                        <Button x:Name="BtnViewIcons" Content="Grid View" Width="80" Height="30" FontWeight="SemiBold"/>
                    </StackPanel>
                </Border>
            </StackPanel>
        </Grid>

        <!-- Interactive Control Panel -->
        <Border Grid.Row="1" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="12" Padding="18" Margin="0,0,0,20">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                    <ColumnDefinition Width="200"/>
                    <ColumnDefinition Width="Auto"/>
                    <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>

                <Grid Grid.Column="0" Margin="0,0,8,0">
                    <TextBox x:Name="TxtAppPath" Height="36" VerticalContentAlignment="Center" Padding="10,0"
                             Background="#0F172A" Foreground="#F8FAFC" BorderBrush="#334155" SelectionBrush="#3B82F6"/>
                    <TextBlock x:Name="TxtPathPlaceholder" Text="Browse or drop .exe / shortcut here" Foreground="#64748B"
                               VerticalAlignment="Center" Margin="12,0,0,0" IsHitTestVisible="False"/>
                </Grid>
                <Button x:Name="BtnBrowse" Grid.Column="1" Content="Browse..." Height="36" Margin="0,0,10,0" Padding="14,0"/>

                <ComboBox x:Name="CmbGpuPref" Grid.Column="2" Style="{StaticResource ModernComboBox}" Margin="0,0,10,0" VerticalContentAlignment="Center">
                    <ComboBoxItem Content="Auto (Default)"/>
                    <ComboBoxItem Content="Power Saving (iGPU)"/>
                    <ComboBoxItem Content="High Performance (dGPU)"/>
                </ComboBox>

                <CheckBox x:Name="ChkIsolateNew" Grid.Column="3" Content="Isolate Rules" Foreground="#94A3B8" VerticalAlignment="Center" Margin="0,0,14,0" ToolTip="Isolate from folder group inheritance"/>

                <Button x:Name="BtnSave" Grid.Column="4" Content="Add / Apply" Height="36" Style="{StaticResource PrimaryButton}"/>
            </Grid>
        </Border>

        <!-- Main Workspace (Tab System) -->
        <TabControl x:Name="TabCategories" Grid.Row="2" Background="Transparent" BorderThickness="0">
            <TabControl.Resources>
                <Style TargetType="TabItem">
                    <Setter Property="FontSize" Value="13"/>
                    <Setter Property="FontWeight" Value="SemiBold"/>
                    <Setter Property="Foreground" Value="#94A3B8"/>
                    <Setter Property="Padding" Value="18,10"/>
                    <Setter Property="Margin" Value="0,0,6,12"/>
                    <Setter Property="Template">
                        <Setter.Value>
                            <ControlTemplate TargetType="TabItem">
                                <Border x:Name="tabBorder" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="8" Padding="{TemplateBinding Padding}">
                                    <ContentPresenter ContentSource="Header" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                                </Border>
                                <ControlTemplate.Triggers>
                                    <Trigger Property="IsMouseOver" Value="True">
                                        <Setter TargetName="tabBorder" Property="Background" Value="#263449"/>
                                        <Setter Property="Foreground" Value="#E2E8F0"/>
                                    </Trigger>
                                    <Trigger Property="IsSelected" Value="True">
                                        <Setter TargetName="tabBorder" Property="Background" Value="#3B82F6"/>
                                        <Setter TargetName="tabBorder" Property="BorderBrush" Value="#3B82F6"/>
                                        <Setter Property="Foreground" Value="#FFFFFF"/>
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </Setter.Value>
                    </Setter>
                </Style>
            </TabControl.Resources>

            <!-- ALL ITEMS TAB -->
            <TabItem x:Name="TabAll" Header="All Applications">
                <Grid Margin="0,4,0,0">
                    <Border x:Name="GridAllContainer" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="10" Visibility="Visible" Padding="2">
                        <DataGrid x:Name="GridAll" AutoGenerateColumns="False" CanUserAddRows="False" RowHeight="44" IsReadOnly="True" SelectionMode="Extended">
                            <DataGrid.Columns>
                                <DataGridTemplateColumn Header="Application / Game" Width="260">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Margin="10,0">
                                                <Grid Width="24" Height="24" Margin="0,0,10,0">
                                                            <Image Source="{Binding GameIcon}" Width="24" Height="24" RenderOptions.BitmapScalingMode="HighQuality" Visibility="{Binding GameIconVisibility}"/>
                                                            <Image Source="{Binding AppIcon}" Width="24" Height="24" RenderOptions.BitmapScalingMode="HighQuality" Visibility="{Binding AppIconVisibility}"/>
                                                        </Grid>
                                                <TextBlock Text="{Binding DisplayName}" VerticalAlignment="Center" FontWeight="SemiBold" Foreground="#F8FAFC" TextTrimming="CharacterEllipsis" ToolTip="{Binding SgdbTitle}"/>
                                            </StackPanel>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTextColumn Header="Type" Binding="{Binding Category}" Width="90"/>
                                <DataGridTextColumn Header="Executable" Binding="{Binding Executable}" Width="150"/>
                                <DataGridTemplateColumn Header="GPU Mode" Width="180">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <Border Background="{Binding BadgeColor}" CornerRadius="12" Padding="10,4" HorizontalAlignment="Left" VerticalAlignment="Center">
                                                <TextBlock Text="{Binding PreferenceText}" Foreground="#FFFFFF" FontSize="11" FontWeight="Bold"/>
                                            </Border>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTemplateColumn Header="Isolated" Width="80">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <CheckBox IsChecked="{Binding CustomOverride, Mode=OneWay}" IsEnabled="False" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTextColumn Header="Executable Path" Binding="{Binding Path}" Width="*"/>
                            </DataGrid.Columns>
                        </DataGrid>
                    </Border>

                    <Border x:Name="IconsAllContainer" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="10" Visibility="Collapsed" Padding="14">
                        <ListBox x:Name="IconsAll" Background="Transparent" BorderThickness="0" SelectionMode="Extended"
                                 ScrollViewer.CanContentScroll="True"
                                 ScrollViewer.VerticalScrollBarVisibility="Auto"
                                 ScrollViewer.HorizontalScrollBarVisibility="Disabled">
                            <ListBox.ItemsPanel>
                                <ItemsPanelTemplate>
                                    <WrapPanel HorizontalAlignment="Stretch"/>
                                </ItemsPanelTemplate>
                            </ListBox.ItemsPanel>
                            <ListBox.ItemContainerStyle>
                                <Style TargetType="ListBoxItem">
                                    <Setter Property="Margin" Value="7"/>
                                    <Setter Property="Padding" Value="0"/>
                                    <Setter Property="Background" Value="{Binding GroupColor}"/>
                                    <Setter Property="Foreground" Value="#F8FAFC"/>
                                    <Setter Property="Cursor" Value="Hand"/>
                                    <Setter Property="Template">
                                        <Setter.Value>
                                            <ControlTemplate TargetType="ListBoxItem">
                                                <Border x:Name="card" Width="172" Height="300" Padding="11"
                                                        Background="{TemplateBinding Background}"
                                                        BorderBrush="#334155" BorderThickness="1" CornerRadius="12"
                                                        SnapsToDevicePixels="True">
                                                    <Border.Effect>
                                                        <DropShadowEffect Color="#000000" Direction="270" ShadowDepth="2" BlurRadius="10" Opacity="0.30"/>
                                                    </Border.Effect>
                                                    <ContentPresenter/>
                                                </Border>
                                                <ControlTemplate.Triggers>
                                                    <Trigger Property="IsMouseOver" Value="True">
                                                        <Setter TargetName="card" Property="Background" Value="#16233A"/>
                                                        <Setter TargetName="card" Property="BorderBrush" Value="#3B82F6"/>
                                                    </Trigger>
                                                    <Trigger Property="IsSelected" Value="True">
                                                        <Setter TargetName="card" Property="Background" Value="#1D4ED8"/>
                                                        <Setter TargetName="card" Property="BorderBrush" Value="#60A5FA"/>
                                                    </Trigger>
                                                </ControlTemplate.Triggers>
                                            </ControlTemplate>
                                        </Setter.Value>
                                    </Setter>
                                </Style>
                            </ListBox.ItemContainerStyle>
                            <ListBox.ItemTemplate>
                                <DataTemplate>
                                    <Grid Width="150">
                                        <Grid.RowDefinitions>
                                            <RowDefinition Height="180"/>
                                            <RowDefinition Height="32"/>
                                            <RowDefinition Height="Auto"/>
                                            <RowDefinition Height="*"/>
                                        </Grid.RowDefinitions>
                                        <Grid Grid.Row="0" HorizontalAlignment="Center" VerticalAlignment="Top" Margin="0,0,0,4">
                                            <Image Source="{Binding CoverImage}" Width="120" Height="180" Stretch="Uniform"
                                                   HorizontalAlignment="Center" VerticalAlignment="Top" RenderOptions.BitmapScalingMode="HighQuality"
                                                   Visibility="{Binding CoverVisibility}"/>
                                            <Image Source="{Binding AppIcon}" Width="44" Height="44" Margin="0,6,0,0"
                                                   HorizontalAlignment="Center" VerticalAlignment="Center" RenderOptions.BitmapScalingMode="HighQuality"
                                                   Visibility="{Binding CoverFallbackVisibility}"/>
                                        </Grid>
                                        <TextBlock Grid.Row="1" Text="{Binding DisplayName}" FontWeight="SemiBold" FontSize="12" LineHeight="15"
                                                   TextAlignment="Center" TextWrapping="Wrap" TextTrimming="CharacterEllipsis"
                                                   VerticalAlignment="Center" Foreground="#F8FAFC" Margin="0,2,0,0" ToolTip="{Binding SgdbTitle}"/>
                                        <Border Grid.Row="2" Background="{Binding BadgeColor}" CornerRadius="10" Padding="9,2"
                                                HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,5,0,0">
                                            <TextBlock Text="{Binding PreferenceText}" Foreground="#FFFFFF" FontSize="10" FontWeight="Bold"/>
                                        </Border>
                                        <TextBlock Grid.Row="3" Text="[Isolated]" FontSize="9" FontWeight="Bold" Foreground="#60A5FA"
                                                   HorizontalAlignment="Center" VerticalAlignment="Bottom" Margin="0,0,0,1"
                                                   Visibility="{Binding CustomOverrideVisibility}"/>
                                    </Grid>
                                </DataTemplate>
                            </ListBox.ItemTemplate>
                        </ListBox>
                    </Border>
                </Grid>
            </TabItem>

            <!-- GAMES TAB -->
            <TabItem x:Name="TabGames" Header="Games">
                <Grid Margin="0,4,0,0">
                    <Border x:Name="GridGamesContainer" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="10" Visibility="Visible" Padding="2">
                        <DataGrid x:Name="GridGames" AutoGenerateColumns="False" CanUserAddRows="False" RowHeight="44" IsReadOnly="True" SelectionMode="Extended">
                            <DataGrid.Columns>
                                <DataGridTemplateColumn Header="Game Title" Width="280">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Margin="10,0">
                                                <Grid Width="24" Height="24" Margin="0,0,10,0">
                                                            <Image Source="{Binding GameIcon}" Width="24" Height="24" RenderOptions.BitmapScalingMode="HighQuality" Visibility="{Binding GameIconVisibility}"/>
                                                            <Image Source="{Binding AppIcon}" Width="24" Height="24" RenderOptions.BitmapScalingMode="HighQuality" Visibility="{Binding AppIconVisibility}"/>
                                                        </Grid>
                                                <TextBlock Text="{Binding DisplayName}" VerticalAlignment="Center" FontWeight="SemiBold" Foreground="#F8FAFC" TextTrimming="CharacterEllipsis" ToolTip="{Binding SgdbTitle}"/>
                                            </StackPanel>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTextColumn Header="Executable" Binding="{Binding Executable}" Width="160"/>
                                <DataGridTemplateColumn Header="GPU Mode" Width="180">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <Border Background="{Binding BadgeColor}" CornerRadius="12" Padding="10,4" HorizontalAlignment="Left" VerticalAlignment="Center">
                                                <TextBlock Text="{Binding PreferenceText}" Foreground="#FFFFFF" FontSize="11" FontWeight="Bold"/>
                                            </Border>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTemplateColumn Header="Isolated" Width="80">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <CheckBox IsChecked="{Binding CustomOverride, Mode=OneWay}" IsEnabled="False" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTextColumn Header="Executable Path" Binding="{Binding Path}" Width="*"/>
                            </DataGrid.Columns>
                        </DataGrid>
                    </Border>

                    <Border x:Name="IconsGamesContainer" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="10" Visibility="Collapsed" Padding="14">
                        <ListBox x:Name="IconsGames" Background="Transparent" BorderThickness="0" SelectionMode="Extended"
                                 ScrollViewer.CanContentScroll="True"
                                 ScrollViewer.VerticalScrollBarVisibility="Auto"
                                 ScrollViewer.HorizontalScrollBarVisibility="Disabled">
                            <ListBox.ItemsPanel>
                                <ItemsPanelTemplate>
                                    <WrapPanel HorizontalAlignment="Stretch"/>
                                </ItemsPanelTemplate>
                            </ListBox.ItemsPanel>
                            <ListBox.ItemContainerStyle>
                                <Style TargetType="ListBoxItem">
                                    <Setter Property="Margin" Value="7"/>
                                    <Setter Property="Padding" Value="0"/>
                                    <Setter Property="Background" Value="{Binding GroupColor}"/>
                                    <Setter Property="Foreground" Value="#F8FAFC"/>
                                    <Setter Property="Cursor" Value="Hand"/>
                                    <Setter Property="Template">
                                        <Setter.Value>
                                            <ControlTemplate TargetType="ListBoxItem">
                                                <Border x:Name="card" Width="172" Height="300" Padding="11"
                                                        Background="{TemplateBinding Background}"
                                                        BorderBrush="#334155" BorderThickness="1" CornerRadius="12"
                                                        SnapsToDevicePixels="True">
                                                    <Border.Effect>
                                                        <DropShadowEffect Color="#000000" Direction="270" ShadowDepth="2" BlurRadius="10" Opacity="0.30"/>
                                                    </Border.Effect>
                                                    <ContentPresenter/>
                                                </Border>
                                                <ControlTemplate.Triggers>
                                                    <Trigger Property="IsMouseOver" Value="True">
                                                        <Setter TargetName="card" Property="Background" Value="#16233A"/>
                                                        <Setter TargetName="card" Property="BorderBrush" Value="#3B82F6"/>
                                                    </Trigger>
                                                    <Trigger Property="IsSelected" Value="True">
                                                        <Setter TargetName="card" Property="Background" Value="#1D4ED8"/>
                                                        <Setter TargetName="card" Property="BorderBrush" Value="#60A5FA"/>
                                                    </Trigger>
                                                </ControlTemplate.Triggers>
                                            </ControlTemplate>
                                        </Setter.Value>
                                    </Setter>
                                </Style>
                            </ListBox.ItemContainerStyle>
                            <ListBox.ItemTemplate>
                                <DataTemplate>
                                    <Grid Width="150">
                                        <Grid.RowDefinitions>
                                            <RowDefinition Height="180"/>
                                            <RowDefinition Height="32"/>
                                            <RowDefinition Height="Auto"/>
                                            <RowDefinition Height="*"/>
                                        </Grid.RowDefinitions>
                                        <Grid Grid.Row="0" HorizontalAlignment="Center" VerticalAlignment="Top" Margin="0,0,0,4">
                                            <Image Source="{Binding CoverImage}" Width="120" Height="180" Stretch="Uniform"
                                                   HorizontalAlignment="Center" VerticalAlignment="Top" RenderOptions.BitmapScalingMode="HighQuality"
                                                   Visibility="{Binding CoverVisibility}"/>
                                            <Image Source="{Binding AppIcon}" Width="44" Height="44" Margin="0,6,0,0"
                                                   HorizontalAlignment="Center" VerticalAlignment="Center" RenderOptions.BitmapScalingMode="HighQuality"
                                                   Visibility="{Binding CoverFallbackVisibility}"/>
                                        </Grid>
                                        <TextBlock Grid.Row="1" Text="{Binding DisplayName}" FontWeight="SemiBold" FontSize="12" LineHeight="15"
                                                   TextAlignment="Center" TextWrapping="Wrap" TextTrimming="CharacterEllipsis"
                                                   VerticalAlignment="Center" Foreground="#F8FAFC" Margin="0,2,0,0" ToolTip="{Binding SgdbTitle}"/>
                                        <Border Grid.Row="2" Background="{Binding BadgeColor}" CornerRadius="10" Padding="9,2"
                                                HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,5,0,0">
                                            <TextBlock Text="{Binding PreferenceText}" Foreground="#FFFFFF" FontSize="10" FontWeight="Bold"/>
                                        </Border>
                                        <TextBlock Grid.Row="3" Text="[Isolated]" FontSize="9" FontWeight="Bold" Foreground="#60A5FA"
                                                   HorizontalAlignment="Center" VerticalAlignment="Bottom" Margin="0,0,0,1"
                                                   Visibility="{Binding CustomOverrideVisibility}"/>
                                    </Grid>
                                </DataTemplate>
                            </ListBox.ItemTemplate>
                        </ListBox>
                    </Border>
                </Grid>
            </TabItem>

            <!-- APPS TAB -->
            <TabItem x:Name="TabApps" Header="Desktop Apps">
                <Grid Margin="0,4,0,0">
                    <Border x:Name="GridAppsContainer" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="10" Visibility="Visible" Padding="2">
                        <DataGrid x:Name="GridApps" AutoGenerateColumns="False" CanUserAddRows="False" RowHeight="44" IsReadOnly="True" SelectionMode="Extended">
                            <DataGrid.Columns>
                                <DataGridTemplateColumn Header="Application" Width="280">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Margin="10,0">
                                                <Grid Width="24" Height="24" Margin="0,0,10,0">
                                                            <Image Source="{Binding GameIcon}" Width="24" Height="24" RenderOptions.BitmapScalingMode="HighQuality" Visibility="{Binding GameIconVisibility}"/>
                                                            <Image Source="{Binding AppIcon}" Width="24" Height="24" RenderOptions.BitmapScalingMode="HighQuality" Visibility="{Binding AppIconVisibility}"/>
                                                        </Grid>
                                                <TextBlock Text="{Binding DisplayName}" VerticalAlignment="Center" FontWeight="SemiBold" Foreground="#F8FAFC" TextTrimming="CharacterEllipsis" ToolTip="{Binding SgdbTitle}"/>
                                            </StackPanel>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTextColumn Header="Executable" Binding="{Binding Executable}" Width="160"/>
                                <DataGridTemplateColumn Header="GPU Mode" Width="180">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <Border Background="{Binding BadgeColor}" CornerRadius="12" Padding="10,4" HorizontalAlignment="Left" VerticalAlignment="Center">
                                                <TextBlock Text="{Binding PreferenceText}" Foreground="#FFFFFF" FontSize="11" FontWeight="Bold"/>
                                            </Border>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTemplateColumn Header="Isolated" Width="80">
                                    <DataGridTemplateColumn.CellTemplate>
                                        <DataTemplate>
                                            <CheckBox IsChecked="{Binding CustomOverride, Mode=OneWay}" IsEnabled="False" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                                        </DataTemplate>
                                    </DataGridTemplateColumn.CellTemplate>
                                </DataGridTemplateColumn>
                                <DataGridTextColumn Header="Executable Path" Binding="{Binding Path}" Width="*"/>
                            </DataGrid.Columns>
                        </DataGrid>
                    </Border>

                    <Border x:Name="IconsAppsContainer" Background="#1E293B" BorderBrush="#334155" BorderThickness="1" CornerRadius="10" Visibility="Collapsed" Padding="14">
                        <ListBox x:Name="IconsApps" Background="Transparent" BorderThickness="0" SelectionMode="Extended"
                                 ScrollViewer.CanContentScroll="True"
                                 ScrollViewer.VerticalScrollBarVisibility="Auto"
                                 ScrollViewer.HorizontalScrollBarVisibility="Disabled">
                            <ListBox.ItemsPanel>
                                <ItemsPanelTemplate>
                                    <WrapPanel HorizontalAlignment="Stretch"/>
                                </ItemsPanelTemplate>
                            </ListBox.ItemsPanel>
                            <ListBox.ItemContainerStyle>
                                <Style TargetType="ListBoxItem">
                                    <Setter Property="Margin" Value="7"/>
                                    <Setter Property="Padding" Value="0"/>
                                    <Setter Property="Background" Value="{Binding GroupColor}"/>
                                    <Setter Property="Foreground" Value="#F8FAFC"/>
                                    <Setter Property="Cursor" Value="Hand"/>
                                    <Setter Property="Template">
                                        <Setter.Value>
                                            <ControlTemplate TargetType="ListBoxItem">
                                                <Border x:Name="card" Width="172" Height="300" Padding="11"
                                                        Background="{TemplateBinding Background}"
                                                        BorderBrush="#334155" BorderThickness="1" CornerRadius="12"
                                                        SnapsToDevicePixels="True">
                                                    <Border.Effect>
                                                        <DropShadowEffect Color="#000000" Direction="270" ShadowDepth="2" BlurRadius="10" Opacity="0.30"/>
                                                    </Border.Effect>
                                                    <ContentPresenter/>
                                                </Border>
                                                <ControlTemplate.Triggers>
                                                    <Trigger Property="IsMouseOver" Value="True">
                                                        <Setter TargetName="card" Property="Background" Value="#16233A"/>
                                                        <Setter TargetName="card" Property="BorderBrush" Value="#3B82F6"/>
                                                    </Trigger>
                                                    <Trigger Property="IsSelected" Value="True">
                                                        <Setter TargetName="card" Property="Background" Value="#1D4ED8"/>
                                                        <Setter TargetName="card" Property="BorderBrush" Value="#60A5FA"/>
                                                    </Trigger>
                                                </ControlTemplate.Triggers>
                                            </ControlTemplate>
                                        </Setter.Value>
                                    </Setter>
                                </Style>
                            </ListBox.ItemContainerStyle>
                            <ListBox.ItemTemplate>
                                <DataTemplate>
                                    <Grid Width="150">
                                        <Grid.RowDefinitions>
                                            <RowDefinition Height="180"/>
                                            <RowDefinition Height="32"/>
                                            <RowDefinition Height="Auto"/>
                                            <RowDefinition Height="*"/>
                                        </Grid.RowDefinitions>
                                        <Grid Grid.Row="0" HorizontalAlignment="Center" VerticalAlignment="Top" Margin="0,0,0,4">
                                            <Image Source="{Binding CoverImage}" Width="120" Height="180" Stretch="Uniform"
                                                   HorizontalAlignment="Center" VerticalAlignment="Top" RenderOptions.BitmapScalingMode="HighQuality"
                                                   Visibility="{Binding CoverVisibility}"/>
                                            <Image Source="{Binding AppIcon}" Width="44" Height="44" Margin="0,6,0,0"
                                                   HorizontalAlignment="Center" VerticalAlignment="Center" RenderOptions.BitmapScalingMode="HighQuality"
                                                   Visibility="{Binding CoverFallbackVisibility}"/>
                                        </Grid>
                                        <TextBlock Grid.Row="1" Text="{Binding DisplayName}" FontWeight="SemiBold" FontSize="12" LineHeight="15"
                                                   TextAlignment="Center" TextWrapping="Wrap" TextTrimming="CharacterEllipsis"
                                                   VerticalAlignment="Center" Foreground="#F8FAFC" Margin="0,2,0,0" ToolTip="{Binding SgdbTitle}"/>
                                        <Border Grid.Row="2" Background="{Binding BadgeColor}" CornerRadius="10" Padding="9,2"
                                                HorizontalAlignment="Center" VerticalAlignment="Center" Margin="0,5,0,0">
                                            <TextBlock Text="{Binding PreferenceText}" Foreground="#FFFFFF" FontSize="10" FontWeight="Bold"/>
                                        </Border>
                                        <TextBlock Grid.Row="3" Text="[Isolated]" FontSize="9" FontWeight="Bold" Foreground="#60A5FA"
                                                   HorizontalAlignment="Center" VerticalAlignment="Bottom" Margin="0,0,0,1"
                                                   Visibility="{Binding CustomOverrideVisibility}"/>
                                    </Grid>
                                </DataTemplate>
                            </ListBox.ItemTemplate>
                        </ListBox>
                    </Border>
                </Grid>
            </TabItem>
        </TabControl>

        <!-- Footer Bar -->
        <Grid Grid.Row="3" Margin="0,16,0,0">
            <StackPanel HorizontalAlignment="Right" Orientation="Horizontal">
                <ComboBox x:Name="CmbBulk" Style="{StaticResource ModernComboBox}" Width="190" Margin="0,0,8,0">
                    <ComboBoxItem Content="Bulk: Auto"/>
                    <ComboBoxItem Content="Bulk: Power Saving (iGPU)"/>
                    <ComboBoxItem Content="Bulk: High Performance (dGPU)"/>
                </ComboBox>
                <Button x:Name="BtnBulk" Content="Apply to Selected" Margin="0,0,10,0" Height="36"/>
                <Button x:Name="BtnRefresh" Content="Refresh Registry" Margin="0,0,10,0" Height="36"/>
                <Button x:Name="BtnExport" Content="Export" Margin="0,0,10,0" Height="36" ToolTip="Export all rules to a JSON profile"/>
                <Button x:Name="BtnImport" Content="Import" Margin="0,0,10,0" Height="36" ToolTip="Import rules from a JSON profile"/>
                <Button x:Name="BtnDelete" Content="Remove Selected" Background="#EF4444" Foreground="#FFFFFF" BorderThickness="0" FontWeight="SemiBold" Height="36"/>
            </StackPanel>
        </Grid>
    </Grid>
</Window>
'@

#region Load UI
$window = $null
try {
    $reader = (New-Object System.Xml.XmlNodeReader $xaml)
    $window = [Windows.Markup.XamlReader]::Load($reader)
    Write-SmartLog "UI initialized."
} catch {
    Write-SmartLog "Failed to load XAML UI: $_" "ERROR"
    throw
}
#endregion

#region Control references
$TxtAppPath         = $window.FindName("TxtAppPath")
$TxtPathPlaceholder = $window.FindName("TxtPathPlaceholder")
$BtnBrowse          = $window.FindName("BtnBrowse")
$CmbGpuPref         = $window.FindName("CmbGpuPref")
$ChkIsolateNew      = $window.FindName("ChkIsolateNew")
$BtnSave            = $window.FindName("BtnSave")
$TxtSearch          = $window.FindName("TxtSearch")
$TxtSearchPlaceholder = $window.FindName("TxtSearchPlaceholder")

$GridAll        = $window.FindName("GridAll")
$GridGames      = $window.FindName("GridGames")
$GridApps       = $window.FindName("GridApps")

$IconsAll       = $window.FindName("IconsAll")
$IconsGames     = $window.FindName("IconsGames")
$IconsApps      = $window.FindName("IconsApps")

$GridAllContainer   = $window.FindName("GridAllContainer")
$GridGamesContainer = $window.FindName("GridGamesContainer")
$GridAppsContainer  = $window.FindName("GridAppsContainer")

$IconsAllContainer   = $window.FindName("IconsAllContainer")
$IconsGamesContainer = $window.FindName("IconsGamesContainer")
$IconsAppsContainer  = $window.FindName("IconsAppsContainer")

$BtnViewList    = $window.FindName("BtnViewList")
$BtnViewIcons   = $window.FindName("BtnViewIcons")
$BtnRefresh     = $window.FindName("BtnRefresh")
$BtnDelete      = $window.FindName("BtnDelete")
$BtnBulk        = $window.FindName("BtnBulk")
$CmbBulk        = $window.FindName("CmbBulk")
$BtnExport      = $window.FindName("BtnExport")
$BtnImport      = $window.FindName("BtnImport")

$CmbGpuPref.SelectedIndex = 2
$CmbBulk.SelectedIndex = 2
$script:CurrentViewMode = "List"
$script:SearchQuery = ""

$script:SgdbStatus     = $window.FindName("SgdbStatus")
$script:SgdbStatusText = $window.FindName("SgdbStatusText")
#endregion

#region Collections & icon loader
$script:AllCollection   = New-Object System.Collections.ObjectModel.ObservableCollection[Sgs.V4.GpuItem]
$script:GamesCollection = New-Object System.Collections.ObjectModel.ObservableCollection[Sgs.V4.GpuItem]
$script:AppsCollection  = New-Object System.Collections.ObjectModel.ObservableCollection[Sgs.V4.GpuItem]
$script:IconCache  = @{}
$script:IconQueue  = New-Object System.Collections.Queue
#endregion

#region UI helpers
function Show-Message {
    param([string]$Text, [string]$Title = "Smart GPU Switcher", [System.Windows.MessageBoxImage]$Icon = 'Information')
    [System.Windows.MessageBox]::Show($Text, $Title, [System.Windows.MessageBoxButton]::OK, $Icon) | Out-Null
}

function Confirm-Action {
    param([string]$Text, [string]$Title = "Confirm")
    $res = [System.Windows.MessageBox]::Show($Text, $Title, [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Warning)
    return ($res -eq [System.Windows.MessageBoxResult]::Yes)
}
#endregion

#region Search / filter
function Get-FilteredItems {
    param([System.Collections.IEnumerable]$Source)
    if ([string]::IsNullOrWhiteSpace($script:SearchQuery)) { return @($Source) }
    $q = $script:SearchQuery
    return @($Source | Where-Object {
        $_.DisplayName.IndexOf($q, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
        $_.Executable.IndexOf($q, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
        $_.Path.IndexOf($q, [StringComparison]::OrdinalIgnoreCase) -ge 0
    })
}

function Bind-Sources {
    $fa = Get-FilteredItems $script:AllCollection
    $fg = Get-FilteredItems $script:GamesCollection
    $fp = Get-FilteredItems $script:AppsCollection
    $GridAll.ItemsSource   = $fa
    $GridGames.ItemsSource = $fg
    $GridApps.ItemsSource  = $fp
    $IconsAll.ItemsSource  = $fa
    $IconsGames.ItemsSource = $fg
    $IconsApps.ItemsSource  = $fp
}
#endregion

#region Selection helpers
function Get-SelectedItems {
    $set = @{}
    foreach ($c in @($GridAll, $GridGames, $GridApps, $IconsAll, $IconsGames, $IconsApps)) {
        foreach ($it in $c.SelectedItems) {
            if ($it -and $it.Path -and -not $set.ContainsKey([string]$it.Path)) {
                $set[[string]$it.Path] = $it
            }
        }
    }
    return @($set.Values)
}

function Clear-AllSelections {
    @($GridAll, $GridGames, $GridApps, $IconsAll, $IconsGames, $IconsApps) | ForEach-Object { $_.SelectedItems.Clear() }
}

function Restore-Selection {
    param([string[]]$paths)
    $set = @{}
    foreach ($p in $paths) { $set[$p] = $true }
    foreach ($c in @($GridAll, $GridGames, $GridApps, $IconsAll, $IconsGames, $IconsApps)) {
        foreach ($it in $c.ItemsSource) {
            if ($it.Path -and $set.ContainsKey([string]$it.Path)) { $c.SelectedItems.Add($it) }
        }
    }
}

function Reload-PreservingSelection {
    $paths = @(Get-SelectedItems | ForEach-Object { [string]$_.Path })
    Load-GPUData
    Restore-Selection -paths $paths
}
#endregion

#region Data load
function Load-GPUData {
    Write-SmartLog "Reading GPU registry keys..."
    $script:IconTimer.Stop()
    $script:IconQueue.Clear()
    $script:AllCollection.Clear()
    $script:GamesCollection.Clear()
    $script:AppsCollection.Clear()

    $allEntries = [ordered]@{}

    $regHKCU = $null
    $regHKLM = $null
    try { $regHKLM = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Microsoft\DirectX\UserGpuPreferences") }
    catch { Write-SmartLog "HKLM key read failed: $_" "WARN" }
    try { $regHKCU = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Software\Microsoft\DirectX\UserGpuPreferences") }
    catch { Write-SmartLog "HKCU key read failed: $_" "WARN" }

    if (-not $regHKLM) { Write-SmartLog "HKLM UserGpuPreferences key not present or not readable (normal without admin)." "WARN" }
    if (-not $regHKCU) { Write-SmartLog "HKCU UserGpuPreferences key not present (no rules saved yet)." }

    if ($regHKLM) {
        foreach ($name in $regHKLM.GetValueNames()) {
            if (-not [string]::IsNullOrWhiteSpace($name)) { $allEntries[$name] = @{ Value = $regHKLM.GetValue($name); Hive = 'HKLM' } }
        }
        $regHKLM.Close()
    }

    if ($regHKCU) {
        foreach ($name in $regHKCU.GetValueNames()) {
            if (-not [string]::IsNullOrWhiteSpace($name)) { $allEntries[$name] = @{ Value = $regHKCU.GetValue($name); Hive = 'HKCU' } }
        }
        $regHKCU.Close()
    }

    foreach ($fullPath in $allEntries.Keys) {
        $val  = $allEntries[$fullPath].Value
        $hive = $allEntries[$fullPath].Hive

        $prefText   = "Auto (Default)"
        $badgeColor = "#64748B"
        $prefIndex  = 0

        if ($val -like "*GpuPreference=1*") {
            $prefText = "Power Saving";    $badgeColor = "#10B981"; $prefIndex = 1
        } elseif ($val -like "*GpuPreference=2*") {
            $prefText = "High Performance"; $badgeColor = "#3B82F6"; $prefIndex = 2
        }

        $isCustom = ($val -like "*CustomOverride=1*")
        $customVis = if ($isCustom) { "Visible" } else { "Collapsed" }

        $exe = [System.IO.Path]::GetFileName($fullPath)
        if ([string]::IsNullOrWhiteSpace($exe)) { $exe = $fullPath }

        $folderName = $null
        try { $folderName = [System.IO.Path]::GetFileName([System.IO.Path]::GetDirectoryName($fullPath)) } catch {}
        if ([string]::IsNullOrWhiteSpace($folderName)) { $folderName = $exe }

        $gameRoot = Resolve-GameRoot -path $fullPath -FallbackName $exe
        if ([string]::IsNullOrWhiteSpace($gameRoot.Name)) { $gameRoot.Name = $exe }

        $category = Get-AppCategory -path $fullPath -exe $exe

        $itemObj = New-Object Sgs.V4.GpuItem
        $itemObj.Path = $fullPath
        $itemObj.Executable = $exe
        $itemObj.DisplayName = $gameRoot.Name
        $itemObj.RootFolder = $folderName
        $itemObj.GroupKey = $gameRoot.Key
        $itemObj.GroupColor = if ($isCustom) { '#475569' } else { Get-GroupColor -key $gameRoot.Key }
        $itemObj.Category = $category
        $itemObj.PreferenceText = $prefText
        $itemObj.BadgeColor = $badgeColor
        $itemObj.PreferenceIndex = $prefIndex
        $itemObj.CustomOverride = $isCustom
        $itemObj.CustomOverrideVisibility = $customVis
        $itemObj.RawValue = $val
        $itemObj.Hive = $hive

        if ($script:IconCache.ContainsKey($fullPath)) {
            $itemObj.AppIcon = $script:IconCache[$fullPath]
        } elseif ($script:ExtractorReady) {
            $script:IconQueue.Enqueue($itemObj)
        }

        $script:AllCollection.Add($itemObj)
        if ($category -eq "Game") { $script:GamesCollection.Add($itemObj) }
        else { $script:AppsCollection.Add($itemObj) }
    }

    $sortedAll = Sort-GPUItems -Items $script:AllCollection
    $script:AllCollection.Clear()
    foreach ($it in $sortedAll) { $script:AllCollection.Add($it) }

    $sortedGames = Sort-GPUItems -Items $script:GamesCollection
    $script:GamesCollection.Clear()
    foreach ($it in $sortedGames) { $script:GamesCollection.Add($it) }

    $sortedApps = Sort-GPUItems -Items $script:AppsCollection
    $script:AppsCollection.Clear()
    foreach ($it in $sortedApps) { $script:AppsCollection.Add($it) }

    Bind-Sources
    Start-SgdbFetch
    if ($script:ExtractorReady -and $script:IconQueue.Count -gt 0) { $script:IconTimer.Start() }
    $hkcuCount = @($script:AllCollection | Where-Object { $_.Hive -eq 'HKCU' }).Count
    $hklmCount = @($script:AllCollection | Where-Object { $_.Hive -eq 'HKLM' }).Count
    Write-SmartLog ("Bound {0} entries ({1} games / {2} apps) | HKCU={3} HKLM={4} | icons queued={5}." -f `
        $script:AllCollection.Count, $script:GamesCollection.Count, $script:AppsCollection.Count, $hkcuCount, $hklmCount, $script:IconQueue.Count)
}
#endregion

#region Icon loader (async, throttled, cached)
$script:IconTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:IconTimer.Interval = [TimeSpan]::FromMilliseconds(40)
$script:IconTimer.Add_Tick({
    $processed = 0
    while ($script:IconQueue.Count -gt 0 -and $processed -lt 10) {
        $item = $script:IconQueue.Dequeue()
        $processed++
        if ($item -is [Sgs.V4.GpuItem] -and $null -eq $item.AppIcon) {
            $p = $item.Path
            if ($script:IconCache.ContainsKey($p)) {
                $item.AppIcon = $script:IconCache[$p]
            } else {
                $icon = $null
                if (Test-Path -LiteralPath $p -ErrorAction SilentlyContinue) {
                    try { $icon = [Sgs.V4.ShellIcon]::GetIcon($p) } catch { Write-SmartLog "Icon extraction failed for $p : $_" "WARN" }
                }
                $script:IconCache[$p] = $icon
                $item.AppIcon = $icon
            }
        }
    }
    if ($script:IconQueue.Count -eq 0) { $script:IconTimer.Stop() }
})
#endregion

#region SteamGridDB covers & icons (async, throttled, disk-cached)
$script:SgdbConfigPath = Join-Path $PSScriptRoot 'SGPUS.config.json'
$script:SgdbApiKey = ''
if (Test-Path -LiteralPath $script:SgdbConfigPath) {
    try {
        $cfg = Get-Content -LiteralPath $script:SgdbConfigPath -Raw | ConvertFrom-Json
        if ($cfg.SteamGridDbApiKey) { $script:SgdbApiKey = [string]$cfg.SteamGridDbApiKey }
    } catch { Write-SmartLog "Failed to read SGPUS.config.json: $_" "WARN" }
}

$script:SgdbCacheDir  = Join-Path $env:LOCALAPPDATA 'SmartGPUSwitcher\sgdb'
$script:SgdbCacheJson = Join-Path $env:LOCALAPPDATA 'SmartGPUSwitcher\sgdb_cache.json'
$script:SgdbMeta = @{}
if (Test-Path -LiteralPath $script:SgdbCacheJson) {
    try {
        $saved = Get-Content -LiteralPath $script:SgdbCacheJson -Raw | ConvertFrom-Json
        foreach ($entry in @($saved)) {
            $script:SgdbMeta[[string]$entry.GroupKey] = @{
                GameId    = [string]$entry.GameId
                SgdbTitle = [string]$entry.SgdbTitle
                CoverPath = [string]$entry.CoverPath
                IconPath  = [string]$entry.IconPath
            }
        }
    } catch { Write-SmartLog "Failed to load SGDB cache: $_" "WARN" }
}

function Save-SgdbCache {
    $arr = foreach ($k in $script:SgdbMeta.Keys) {
        $v = $script:SgdbMeta[$k]
        [PSCustomObject]@{ GroupKey = $k; GameId = $v.GameId; SgdbTitle = $v.SgdbTitle; CoverPath = $v.CoverPath; IconPath = $v.IconPath }
    }
    try {
        if (-not (Test-Path -LiteralPath (Split-Path $script:SgdbCacheJson -Parent))) {
            New-Item -ItemType Directory -Path (Split-Path $script:SgdbCacheJson -Parent) -Force | Out-Null
        }
        $arr | ConvertTo-Json | Set-Content -LiteralPath $script:SgdbCacheJson -Encoding UTF8
    } catch { Write-SmartLog "Failed to save SGDB cache: $_" "WARN" }
}

function Invoke-Sgdb {
    param([string]$Url)
    try {
        return Invoke-RestMethod -Uri $Url -Headers @{ Authorization = "Bearer $($script:SgdbApiKey)" } -TimeoutSec 30
    } catch {
        Write-SmartLog "SGDB request failed: $_" "WARN"
        return $null
    }
}

function Search-SgdbGame {
    param([string]$Name)
    $term = [uri]::EscapeDataString($Name.Trim())
    $res = Invoke-Sgdb -Url "https://www.steamgriddb.com/api/v2/search/autocomplete/$term"
    if (-not $res -or -not $res.success -or -not $res.data) { return $null }
    $normName = (Get-NormalizedName -s $Name)
    $exact = @($res.data | Where-Object { (Get-NormalizedName -s $_.name) -eq $normName }) | Select-Object -First 1
    if ($exact) { return $exact }
    $verifiedSteam = @($res.data | Where-Object { $_.verified -and ($_.types -contains 'steam') }) | Select-Object -First 1
    if ($verifiedSteam) { return $verifiedSteam }
    $verified = @($res.data | Where-Object { $_.verified }) | Select-Object -First 1
    if ($verified) { return $verified }
    return @($res.data)[0]
}

function Get-SgdbCoverUrl {
    param([string]$GameId)
    $res = Invoke-Sgdb -Url "https://www.steamgriddb.com/api/v2/grids/game/$GameId"
    if (-not $res -or -not $res.success -or -not $res.data) { return $null }
    $pref = @($res.data | Where-Object { $_.width -eq 600 -and $_.height -eq 900 -and $_.style -eq 'static' }) | Select-Object -First 1
    if (-not $pref) { $pref = @($res.data | Where-Object { $_.height -eq 900 }) | Select-Object -First 1 }
    if (-not $pref) { $pref = @($res.data)[0] }
    return $pref.url
}

function Get-SgdbIconUrl {
    param([string]$GameId)
    $res = Invoke-Sgdb -Url "https://www.steamgriddb.com/api/v2/icons/game/$GameId"
    if (-not $res -or -not $res.success -or -not $res.data) { return $null }
    return @($res.data)[0].url
}

function Convert-IcoToPng {
    param([string]$IcoPath, [string]$PngPath)
    try {
        $ico = New-Object System.Drawing.Icon($IcoPath)
        try {
            $bmp = $ico.ToBitmap()
            try { $bmp.Save($PngPath, [System.Drawing.Imaging.ImageFormat]::Png) } finally { $bmp.Dispose() }
        } finally { $ico.Dispose() }
        return $true
    } catch { return $false }
}

function New-GameImage {
    param([string]$FilePath, [int]$DecodeWidth = 240)
    if (-not (Test-Path -LiteralPath $FilePath)) { return $null }
    $cacheKey = "$FilePath|$DecodeWidth"
    if ($script:SgdbImageCache.ContainsKey($cacheKey)) { return $script:SgdbImageCache[$cacheKey] }
    try {
        $bmp = New-Object System.Windows.Media.Imaging.BitmapImage
        $bmp.BeginInit()
        $bmp.UriSource = (New-Object System.Uri($FilePath))
        $bmp.DecodePixelWidth = $DecodeWidth
        $bmp.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
        $bmp.EndInit()
        $bmp.Freeze()
        $script:SgdbImageCache[$cacheKey] = $bmp
        return $bmp
    } catch { Write-SmartLog "Failed to load game image $FilePath : $_" "WARN"; return $null }
}

function Resolve-SgdbGroup {
    param([string]$GroupKey, [string]$GameName)
    $meta = @{ GameId = $null; SgdbTitle = $GameName; CoverPath = $null; IconPath = $null }
    $game = Search-SgdbGame -Name $GameName
    if (-not $game) { Write-SmartLog "SGDB: no match for '$GameName' (group $GroupKey)." "WARN"; return $meta }
    $meta.GameId = [string]$game.id
    $meta.SgdbTitle = $game.name

    $md5 = [System.Security.Cryptography.MD5]::Create()
    $safe = ([System.BitConverter]::ToString($md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($GroupKey))).Replace('-', '')).ToLower()
    if (-not (Test-Path -LiteralPath $script:SgdbCacheDir)) { New-Item -ItemType Directory -Path $script:SgdbCacheDir -Force | Out-Null }

    $coverUrl = Get-SgdbCoverUrl -GameId $meta.GameId
    if ($coverUrl) {
        $coverPath = Join-Path $script:SgdbCacheDir "$safe.cover.png"
        try {
            Invoke-WebRequest -Uri $coverUrl -OutFile $coverPath -UseBasicParsing -TimeoutSec 30
            $meta.CoverPath = $coverPath
        } catch { Write-SmartLog "SGDB cover download failed: $_" "WARN" }
    }

    $iconUrl = Get-SgdbIconUrl -GameId $meta.GameId
    if ($iconUrl) {
        $icoPath = Join-Path $script:SgdbCacheDir "$safe.icon.ico"
        $pngPath = Join-Path $script:SgdbCacheDir "$safe.icon.png"
        try {
            Invoke-WebRequest -Uri $iconUrl -OutFile $icoPath -UseBasicParsing -TimeoutSec 30
            if (Convert-IcoToPng -IcoPath $icoPath -PngPath $pngPath) {
                $meta.IconPath = $pngPath
                Remove-Item -LiteralPath $icoPath -Force -ErrorAction SilentlyContinue
            }
        } catch { Write-SmartLog "SGDB icon download failed: $_" "WARN" }
    }
    return $meta
}

function Apply-SgdbToItems {
    param([hashtable]$Meta, [string]$GroupKey)
    if (-not $Meta.CoverPath -and -not $Meta.IconPath) { return }
    $cover = if ($Meta.CoverPath) { New-GameImage -FilePath $Meta.CoverPath } else { $null }
    $icon  = if ($Meta.IconPath)  { New-GameImage -FilePath $Meta.IconPath -DecodeWidth 128 } else { $null }
    if ($null -eq $cover -and $null -eq $icon) { return }
    foreach ($item in $script:AllCollection) {
        if (([string]$item.GroupKey) -eq $GroupKey) {
            if ($null -ne $cover) { $item.CoverImage = $cover }
            if ($null -ne $icon)  { $item.GameIcon = $icon }
        }
    }
}

$script:SgdbQueue = New-Object System.Collections.Queue
$script:SgdbPending = @{}
$script:SgdbImageCache = @{}
$script:SgdbTimer = New-Object System.Windows.Threading.DispatcherTimer
$script:SgdbTimer.Interval = [TimeSpan]::FromMilliseconds(400)
$script:SgdbTimer.Add_Tick({
    $total = $script:SgdbQueue.Count + $script:SgdbPending.Count + 1
    $remaining = $script:SgdbQueue.Count + $script:SgdbPending.Count
    if ($script:SgdbQueue.Count -gt 0 -and $script:SgdbApiKey) {
        $key = $script:SgdbQueue.Dequeue()
        $name = $script:SgdbPending[$key]
        $script:SgdbPending.Remove($key)
        if ($script:SgdbStatus -and $script:SgdbStatusText) {
            $script:SgdbStatusText.Text = "Artwork ($name) [$($script:SgdbQueue.Count + $script:SgdbPending.Count) left]..."
            $script:SgdbStatus.Visibility = "Visible"
        }
        try {
            $meta = Resolve-SgdbGroup -GroupKey $key -GameName $name
            $script:SgdbMeta[$key] = $meta
            Save-SgdbCache
            Apply-SgdbToItems -Meta $meta -GroupKey $key
        } catch { Write-SmartLog "SGDB group '$key' failed: $_" "WARN" }
    }
    if ($script:SgdbQueue.Count -eq 0 -and $script:SgdbPending.Count -eq 0) {
        $script:SgdbTimer.Stop()
        if ($script:SgdbStatus) { $script:SgdbStatus.Visibility = "Collapsed" }
    }
})

function Start-SgdbFetch {
    if (-not $script:SgdbApiKey) { return }
    $seen = @{}
    foreach ($item in $script:AllCollection) {
        if ($item.Category -ne 'Game') { continue }
        $key = [string]$item.GroupKey
        if ([string]::IsNullOrWhiteSpace($key)) { continue }
        if ($seen.ContainsKey($key)) { continue }
        $seen[$key] = $true
        if ($script:SgdbMeta.ContainsKey($key)) {
            Apply-SgdbToItems -Meta $script:SgdbMeta[$key] -GroupKey $key
        } elseif (-not $script:SgdbPending.ContainsKey($key)) {
            $script:SgdbQueue.Enqueue($key)
            $script:SgdbPending[$key] = $item.DisplayName
        }
    }
    if ($script:SgdbQueue.Count -gt 0 -and -not $script:SgdbTimer.IsEnabled) {
        if ($script:SgdbStatus) { $script:SgdbStatus.Visibility = "Visible" }
        $script:SgdbTimer.Start()
    } elseif ($script:SgdbQueue.Count -eq 0) {
        if ($script:SgdbStatus) { $script:SgdbStatus.Visibility = "Collapsed" }
    }
}
#endregion

#region Registry write / delete helpers
function Save-GPUPreference {
    param(
        [string]$exePath,
        [int]$gpuPrefIndex,
        [bool]$isCustomOverride
    )

    $gpuVal = "GpuPreference=$gpuPrefIndex;"
    if ($isCustomOverride) { $gpuVal += "CustomOverride=1;" }

    $regPath = "Software\Microsoft\DirectX\UserGpuPreferences"
    try {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($regPath, $true)
        if (-not $key) { $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($regPath) }
        $key.SetValue($exePath, $gpuVal, [Microsoft.Win32.RegistryValueKind]::String)

        if (-not $isCustomOverride) {
            $targetRoot = (Resolve-GameRoot -path $exePath -FallbackName $exePath).Key
            if (-not [string]::IsNullOrWhiteSpace($targetRoot)) {
                foreach ($item in $script:AllCollection) {
                    if (-not $item.CustomOverride -and ([string]$item.Path -ne $exePath)) {
                        $itemRoot = if ($item.GroupKey) { $item.GroupKey } else { (Resolve-GameRoot -path $item.Path -FallbackName $item.Path).Key }
                        if ($itemRoot -and ($itemRoot -eq $targetRoot)) {
                            $siblingVal = "GpuPreference=$gpuPrefIndex;"
                            $key.SetValue($item.Path, $siblingVal, [Microsoft.Win32.RegistryValueKind]::String)
                        }
                    }
                }
            }
        }
        $key.Close()
        Write-SmartLog "Saved '$exePath' (pref=$gpuPrefIndex, custom=$isCustomOverride)."
        return $true
    } catch {
        Write-SmartLog "Failed to save '$exePath': $_" "ERROR"
        return $false
    }
}

function Set-RawRegistryValue {
    param([string]$name, [string]$value)
    try {
        $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Software\Microsoft\DirectX\UserGpuPreferences")
        $key.SetValue($name, $value, [Microsoft.Win32.RegistryValueKind]::String)
        $key.Close()
        return $true
    } catch {
        Write-SmartLog "Failed to set raw value '$name': $_" "ERROR"
        return $false
    }
}

function Remove-RegistryEntry {
    param([string]$valueName, [string]$PreferredHive = 'HKCU')

    $hives = if ($PreferredHive -eq 'HKLM') {
        @(@([Microsoft.Win32.Registry]::LocalMachine, "SOFTWARE\Microsoft\DirectX\UserGpuPreferences"),
          @([Microsoft.Win32.Registry]::CurrentUser, "Software\Microsoft\DirectX\UserGpuPreferences"))
    } else {
        @(@([Microsoft.Win32.Registry]::CurrentUser, "Software\Microsoft\DirectX\UserGpuPreferences"),
          @([Microsoft.Win32.Registry]::LocalMachine, "SOFTWARE\Microsoft\DirectX\UserGpuPreferences"))
    }

    foreach ($hive in $hives) {
        try {
            $key = $hive[0].OpenSubKey($hive[1], $true)
            if ($key) {
                $found = $null -ne $key.GetValue($valueName, $null)
                if ($found) {
                    $key.DeleteValue($valueName, $false)
                    $key.Close()
                    Write-SmartLog "Removed '$valueName' from $($hive[0])."
                    return $true
                }
                $key.Close()
            }
        } catch {
            Write-SmartLog "Failed to remove '$valueName' from $($hive[0]): $_" "ERROR"
            return $false
        }
    }
    Write-SmartLog "Value '$valueName' not found in either hive."
    return $false
}
#endregion

#region View switchers
$BtnViewList.Add_Click({
    $script:CurrentViewMode = "List"
    Clear-AllSelections
    $GridAllContainer.Visibility   = "Visible"; $IconsAllContainer.Visibility   = "Collapsed"
    $GridGamesContainer.Visibility = "Visible"; $IconsGamesContainer.Visibility = "Collapsed"
    $GridAppsContainer.Visibility  = "Visible"; $IconsAppsContainer.Visibility  = "Collapsed"
})

$BtnViewIcons.Add_Click({
    $script:CurrentViewMode = "Icons"
    Clear-AllSelections
    $GridAllContainer.Visibility   = "Collapsed"; $IconsAllContainer.Visibility   = "Visible"
    $GridGamesContainer.Visibility = "Collapsed"; $IconsGamesContainer.Visibility = "Visible"
    $GridAppsContainer.Visibility  = "Collapsed"; $IconsAppsContainer.Visibility  = "Visible"
})
#endregion

#region Context menu + right-click select
function Get-Ancestor {
    param($obj, [string]$typeName)
    while ($null -ne $obj) {
        if ($obj.GetType().FullName -eq $typeName) { return $obj }
        if ($obj -is [System.Windows.Media.Visual]) { $obj = [System.Windows.Media.VisualTreeHelper]::GetParent($obj) }
        elseif ($obj -is [System.Windows.DependencyObject]) { $obj = [System.Windows.LogicalTreeHelper]::GetParent($obj) }
        else { return $null }
    }
    return $null
}

function Select-ItemAtPoint {
    param($control, $e)
    $src = $e.OriginalSource
    if ($control -is [System.Windows.Controls.DataGrid]) {
        $row = Get-Ancestor -obj $src -typeName 'System.Windows.Controls.DataGridRow'
        if ($row -and $row.Item) {
            $control.SelectedItems.Clear()
            $control.SelectedItem = $row.Item
            $control.CurrentItem = $row.Item
            return $row.Item
        }
    } else {
        $lbi = Get-Ancestor -obj $src -typeName 'System.Windows.Controls.ListBoxItem'
        if ($lbi -and $null -ne $lbi.Content) {
            $control.SelectedItems.Clear()
            $control.SelectedItem = $lbi.Content
            return $lbi.Content
        }
    }
    return $null
}

function Set-GPUOnSelection {
    param($control, [int]$index, [bool]$toggleIsolate)
    $item = $control.SelectedItem
    if (-not $item) { return }
    $custom = if ($toggleIsolate) { -not [bool]$item.CustomOverride } else { [bool]$item.CustomOverride }
    try {
        $ok = Save-GPUPreference -exePath $item.Path -gpuPrefIndex $index -isCustomOverride $custom
        if (-not $ok) { Show-Message "Unable to save a rule. Registry write failed (see log)." -Icon 'Error'; return }
        Reload-PreservingSelection
    } catch {
        Show-Message "Failed to apply preference: $_" -Icon 'Error'
    }
}

function Add-ContextMenuForControl {
    param($control)

    $menu = New-Object System.Windows.Controls.ContextMenu

    $miHigh = New-Object System.Windows.Controls.MenuItem
    $miHigh.Header = "High Performance (dGPU)"
    $miHigh.Add_Click({ Set-GPUOnSelection -control $control -index 2 -toggleIsolate $false })

    $miSave = New-Object System.Windows.Controls.MenuItem
    $miSave.Header = "Power Saving (iGPU)"
    $miSave.Add_Click({ Set-GPUOnSelection -control $control -index 1 -toggleIsolate $false })

    $miAuto = New-Object System.Windows.Controls.MenuItem
    $miAuto.Header = "Auto (Default)"
    $miAuto.Add_Click({ Set-GPUOnSelection -control $control -index 0 -toggleIsolate $false })

    $sep1 = New-Object System.Windows.Controls.Separator

    $miToggle = New-Object System.Windows.Controls.MenuItem
    $miToggle.Header = "Toggle Rule Isolation"
    $miToggle.ToolTip = "Prevent game-group inheritance overriding this entry"
    $miToggle.Add_Click({ Set-GPUOnSelection -control $control -index $control.SelectedItem.PreferenceIndex -toggleIsolate $true })

    $sep2 = New-Object System.Windows.Controls.Separator

    $miRemove = New-Object System.Windows.Controls.MenuItem
    $miRemove.Header = "Remove Rule"
    $miRemove.Add_Click({
        $item = $control.SelectedItem
        if ($item -and (Confirm-Action -Text "Remove rule for '$($item.DisplayName)'?")) {
            Remove-RegistryEntry -valueName $item.Path -PreferredHive $item.Hive | Out-Null
            Reload-PreservingSelection
        }
    })

    $menu.Items.Add($miHigh)  | Out-Null
    $menu.Items.Add($miSave)  | Out-Null
    $menu.Items.Add($miAuto)  | Out-Null
    $menu.Items.Add($sep1)    | Out-Null
    $menu.Items.Add($miToggle)| Out-Null
    $menu.Items.Add($sep2)    | Out-Null
    $menu.Items.Add($miRemove)| Out-Null

    $control.ContextMenu = $menu
    $control.Add_PreviewMouseRightButtonDown({
        param($s, $e)
        Select-ItemAtPoint -control $s -e $e | Out-Null
    })
}

@($GridAll, $GridGames, $GridApps, $IconsAll, $IconsGames, $IconsApps) | ForEach-Object { Add-ContextMenuForControl -control $_ }
#endregion

#region Drag & drop
function Resolve-LnkTarget {
    param([string]$lnkPath)
    if (-not (Test-Path -LiteralPath $lnkPath)) { return $null }
    try {
        $ws = New-Object -ComObject WScript.Shell
        return $ws.CreateShortcut($lnkPath).TargetPath
    } catch { return $null }
}

$mainRoot = $window.Content
$mainRoot.Add_DragOver({
    param($s, $e)
    if ($e.Data.GetDataPresent([System.Windows.DataFormats]::FileDrop)) {
        $e.Effects = [System.Windows.DragDropEffects]::Copy
    } else {
        $e.Effects = [System.Windows.DragDropEffects]::None
    }
    $e.Handled = $true
})

$mainRoot.Add_Drop({
    param($s, $e)
    if ($e.Data.GetDataPresent([System.Windows.DataFormats]::FileDrop)) {
        $files = $e.Data.GetData([System.Windows.DataFormats]::FileDrop)
        foreach ($f in @($files)) {
            $ext = [System.IO.Path]::GetExtension($f).ToLower()
            if ($ext -eq '.exe') {
                $TxtAppPath.Text = $f
                break
            } elseif ($ext -eq '.lnk') {
                $target = Resolve-LnkTarget -lnkPath $f
                if ($target) { $TxtAppPath.Text = $target; break }
            }
        }
        $e.Handled = $true
    }
})
#endregion

#region Placeholder toggles
$TxtSearch.Add_TextChanged({
    if ($TxtSearch.Text.Length -eq 0) { $TxtSearchPlaceholder.Visibility = "Visible" } else { $TxtSearchPlaceholder.Visibility = "Collapsed" }
    $script:SearchQuery = $TxtSearch.Text.Trim()
    Bind-Sources
})

$TxtAppPath.Add_TextChanged({
    if ($TxtAppPath.Text.Length -eq 0) { $TxtPathPlaceholder.Visibility = "Visible" } else { $TxtPathPlaceholder.Visibility = "Collapsed" }
})
#endregion

#region Double-click fill handlers
@($GridAll, $GridGames, $GridApps, $IconsAll, $IconsGames, $IconsApps) | ForEach-Object {
    $_.Add_MouseDoubleClick({
        param($sender, $e)
        if ($sender.SelectedItem) {
            $TxtAppPath.Text = $sender.SelectedItem.Path
            $CmbGpuPref.SelectedIndex = $sender.SelectedItem.PreferenceIndex
            $ChkIsolateNew.IsChecked = [bool]$sender.SelectedItem.CustomOverride
        }
    })
}
#endregion

#region Event Handlers
$BtnBrowse.Add_Click({
    $dlg = New-Object Microsoft.Win32.OpenFileDialog
    $dlg.Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*"
    if ($dlg.ShowDialog()) { $TxtAppPath.Text = $dlg.FileName }
})

$BtnSave.Add_Click({
    $exePath = $TxtAppPath.Text.Trim()
    if ([string]::IsNullOrWhiteSpace($exePath)) { Show-Message "Enter an executable or folder path, or drop a file/shortcut." -Icon 'Information'; return }

    $isFile = [System.IO.File]::Exists($exePath)
    $isDir  = [System.IO.Directory]::Exists($exePath)
    if (-not $isFile -and -not $isDir) {
        Show-Message "Path does not exist:`n$exePath" -Title "Invalid Path" -Icon 'Warning'
        return
    }

    $idx = $CmbGpuPref.SelectedIndex
    if ($idx -lt 0) { $idx = 0 }
    $custom = [bool]$ChkIsolateNew.IsChecked

    $ok = Save-GPUPreference -exePath $exePath -gpuPrefIndex $idx -isCustomOverride $custom
    if (-not $ok) { Show-Message "Unable to write to the registry. Check permissions and the log file." -Icon 'Error'; return }

    $TxtAppPath.Text = ""
    $ChkIsolateNew.IsChecked = $false
    Reload-PreservingSelection
})

$BtnDelete.Add_Click({
    $selectedItems = Get-SelectedItems
    if ($selectedItems.Count -eq 0) { Show-Message "Nothing selected." -Icon 'Information'; return }
    if (-not (Confirm-Action -Text "Remove $($selectedItems.Count) rule(s)?")) { return }

    $removed = 0
    foreach ($item in $selectedItems) {
        if ($item -and $item.Path) {
            if (Remove-RegistryEntry -valueName $item.Path -PreferredHive $item.Hive) { $removed++ }
        }
    }
    Show-Message "Removed $removed rule(s)." -Icon 'Information'
    Reload-PreservingSelection
})

$BtnBulk.Add_Click({
    $selectedItems = Get-SelectedItems
    if ($selectedItems.Count -eq 0) { Show-Message "Select one or more rows first." -Icon 'Information'; return }
    $idx = $CmbBulk.SelectedIndex
    if ($idx -lt 0) { $idx = 0 }

    $ok = 0
    foreach ($item in $selectedItems) {
        if (Save-GPUPreference -exePath $item.Path -gpuPrefIndex $idx -isCustomOverride ([bool]$item.CustomOverride)) { $ok++ }
    }
    Show-Message "Applied preference to $ok of $($selectedItems.Count) selected rule(s)."
    Reload-PreservingSelection
})

$BtnRefresh.Add_Click({ Load-GPUData })

$BtnExport.Add_Click({
    $dlg = New-Object Microsoft.Win32.SaveFileDialog
    $dlg.Filter = "JSON profile (*.json)|*.json"
    $dlg.FileName = "SmartGPUSwitcher.json"
    if ($dlg.ShowDialog()) {
        $data = foreach ($k in $script:AllCollection) {
            [PSCustomObject]@{ Path = $k.Path; Value = $k.RawValue; Hive = $k.Hive }
        }
        $data | ConvertTo-Json | Set-Content -LiteralPath $dlg.FileName -Encoding UTF8
        $count = @($data).Count
        Write-SmartLog "Exported $count rules to $($dlg.FileName)."
        Show-Message "Exported $count rule(s) to:`n$($dlg.FileName)"
    }
})

$BtnImport.Add_Click({
    $dlg = New-Object Microsoft.Win32.OpenFileDialog
    $dlg.Filter = "JSON profile (*.json)|*.json"
    if ($dlg.ShowDialog()) {
        $data = Get-Content -LiteralPath $dlg.FileName -Raw | ConvertFrom-Json
        $ok = 0
        foreach ($entry in @($data)) {
            if ($entry.Path -and $entry.Value) {
                if (Set-RawRegistryValue -name $entry.Path -value $entry.Value) { $ok++ }
            }
        }
        Write-SmartLog "Imported $ok rules from $($dlg.FileName)."
        Show-Message "Imported $ok rule(s)."
        Reload-PreservingSelection
    }
})
#endregion

#region Run App
Load-GPUData
$window.ShowDialog() | Out-Null
#endregion