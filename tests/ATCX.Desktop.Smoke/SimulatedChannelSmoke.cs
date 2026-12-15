using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using ATCX.Core.Acc;
using ATCX.Core.Airports;
using ATCX.Desktop;

internal static class SimulatedChannelSmoke
{
    public static void Check(MainWindow main)
    {
        // Create an owner handle without opening the main settings UI or initiating a connection.
        _ = new WindowInteropHelper(main).EnsureHandle();
        var button = (Button)main.FindName("OpenSimChannelsButton");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var viewer = main.OwnedWindows.OfType<SimulatedChannelWindow>().Single();
        try
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!ReferenceEquals(main.OwnedWindows.OfType<SimulatedChannelWindow>().Single(), viewer))
                throw new Exception("SIM lookup must reuse the open viewer.");

            var city = (TextBox)viewer.FindName("CitySearch");
            var airport = (TextBox)viewer.FindName("AirportSearch");
            var cities = (DataGrid)viewer.FindName("Cities");
            var airports = (DataGrid)viewer.FindName("Airports");
            int original = cities.Items.Count;
            if (!cities.IsReadOnly || !airports.IsReadOnly || original == 0)
                throw new Exception("SIM lookup must expose read-only directories.");

            city.Text = "北京";
            airport.Text = "zbad";
            if (cities.Items.OfType<SimulatedCity>().Single().Channels[1] != "SIM-190.105" ||
                airports.Items.OfType<SimulatedAirportChannels>().Single().Delivery != "SIM-200.000")
                throw new Exception("Beijing SIM lookup returned incorrect channels.");
            city.Text = " CN-370100 ";
            airport.Text = "ZSJN";
            if (cities.Items.OfType<SimulatedCity>().Single().Channels[0] != "SIM-192.125" ||
                airports.Items.OfType<SimulatedAirportChannels>().Single().Delivery != "SIM-200.030")
                throw new Exception("Jinan SIM lookup returned incorrect channels.");
            airport.Text = "北京大兴";
            if (airports.Items.OfType<SimulatedAirportChannels>().Single().AirportId != "ZBAD")
                throw new Exception("SIM airport name filter did not find ZBAD.");
            airport.Text = "????";
            if (airports.Items.Count != 0 || cities.Items.Count != 1)
                throw new Exception("Airport search must not infer or clear a city.");
            city.Text = "未编入的城市";
            if (cities.Items.Count != 0) throw new Exception("Unknown city used a SIM fallback.");
            city.Clear();
            if (cities.Items.Count != original) throw new Exception("Clearing SIM search failed.");
        }
        finally { viewer.Close(); }
        Console.WriteLine("PASS: read-only SIM channel directory from settings.");
        SimulatedCityEntrySmoke.Check();
    }
}
