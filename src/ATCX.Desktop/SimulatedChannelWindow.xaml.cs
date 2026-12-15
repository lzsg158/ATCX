using System.IO;
using System.Windows;
using ATCX.Core.Acc;
using ATCX.Core.Airports;

namespace ATCX.Desktop;

public partial class MainWindow
{
    private void OpenSimulatedChannels(object sender, RoutedEventArgs e)
    {
        var previous = OwnedWindows.OfType<SimulatedChannelWindow>().FirstOrDefault();
        if (previous is not null)
        {
            if (previous.WindowState == WindowState.Minimized) previous.WindowState = WindowState.Normal;
            previous.Activate();
            return;
        }
        try
        {
            new SimulatedChannelWindow { Owner = this }.Show();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
            or InvalidOperationException or FormatException or OverflowException)
        {
            Status.Text = "虚拟频道目录无法读取或校验失败。未使用替代频道。";
        }
    }
}

/// <summary>Offline directory only: no simulator, routing or controller references.</summary>
public partial class SimulatedChannelWindow : Window
{
    public SimulatedChannelWindow()
    {
        InitializeComponent();
        var cities = SimulatedCityDirectory.LoadDefault().Cities;
        var airports = new SimulatedAirportChannelDirectory().GetAll();

        void FilterCities()
        {
            string query = CitySearch.Text.Trim();
            var matches = cities.Where(c => Contains(c.Name, query) ||
                Contains(c.Province, query) || Contains(c.Id, query)).ToArray();
            Cities.ItemsSource = matches;
            CityStatus.Text = $"城市区域 · SIM　{matches.Length} / {cities.Count}";
        }

        void FilterAirports()
        {
            string query = AirportSearch.Text.Trim();
            var matches = airports.Where(a => Contains(a.AirportId, query) || Contains(a.NameZh, query)).ToArray();
            Airports.ItemsSource = matches;
            AirportStatus.Text = $"机场席位 · SIM　{matches.Length} / {airports.Count}";
        }

        CitySearch.TextChanged += (_, _) => FilterCities();
        AirportSearch.TextChanged += (_, _) => FilterAirports();
        FilterCities();
        FilterAirports();
        CitySearch.Focus();
    }

    private static bool Contains(string value, string query) =>
        value.Contains(query, StringComparison.OrdinalIgnoreCase);
}
