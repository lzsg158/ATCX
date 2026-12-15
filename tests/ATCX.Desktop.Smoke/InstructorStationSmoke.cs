using System.Windows;
using System.Windows.Controls;
using ATCX.Core.Continuity;
using ATCX.Core.Control;
using ATCX.Core.Domain;
using ATCX.Desktop;
using ATCX.Speech.VoicePro;

internal static class InstructorStationSmoke
{
    // Use the production MainWindow.OpenFlight handler, not a mocked controller.
    // Evidence here is synthetic only. Neither ASR nor external devices are started.
    public static void Check()
    {
        const string setting = "ATCX_SUPERVISED_TRAINING";
        var saved = Environment.GetEnvironmentVariable(setting);
        const string separate = "ATCX_SUPERVISED_SEATS";
        var savedSeparate = Environment.GetEnvironmentVariable(separate);
        var main = new MainWindow();
        static void Click(Window w, string name) =>
            ((Button)w.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            main.Show();
            Environment.SetEnvironmentVariable(setting, null);
            Environment.SetEnvironmentVariable(separate, "1");
            Click(main, "OpenTraining");
            var advisory = main.OwnedWindows.OfType<FlightWindow>().Single();
            Click(advisory, "StartButton");
            if (advisory.OwnedWindows.OfType<InstructorStation>().Any() ||
                advisory.OwnedWindows.OfType<ReceiverStation>().Any() ||
                !((TextBox)advisory.FindName("Transcript")).Text.Contains("未接入模拟管制器", StringComparison.Ordinal))
                throw new Exception("Default launch must be advisory.");
            Click(advisory, "EndButton");
            advisory.Close();

            Environment.SetEnvironmentVariable(setting, "1");
            Environment.SetEnvironmentVariable(separate, null);
            Click(main, "OpenTraining");
            var flight = main.OwnedWindows.OfType<FlightWindow>().Single();
            var station = flight.OwnedWindows.OfType<InstructorStation>().Single();
            var pilot = (ComboBox)flight.FindName("Pilot");
            void Submit(string words)
            {
                flight.UpdateLayout();
                pilot.ApplyTemplate();
                var editor = (TextBox)pilot.Template.FindName("PART_EditableTextBox", pilot);
                editor.Text = words;
                Click(flight, "SendButton");
            }
            void Operate(InstructorAction action)
            {
                flight.Publish(new(DateTimeOffset.UtcNow, true, 50, 0, 0)
                {
                    Simulator = new(1, "A320", "Synthetic A320")
                });
                Click(station, "RefreshFrame");
                ((ComboBox)station.FindName("Actor")).SelectedItem = ControllerPosition.Ground;
                ((ComboBox)station.FindName("Operation")).SelectedItem = action;
                ((ComboBox)station.FindName("Instruction")).SelectedItem = ClearanceKind.HoldPosition;
                ((TextBox)station.FindName("Airport")).Text = "ZBAD";
                foreach (var field in new[] { "Runway", "Traffic", "Weather" })
                    ((CheckBox)station.FindName(field)).IsChecked = true;
                Click(station, "ApplyAction");
            }

            Click(flight, "StartButton");
            Submit("正在推出");
            Operate(InstructorAction.Accept);
            Operate(InstructorAction.CompleteHandoff);
            Operate(InstructorAction.Issue);
            var transcript = (TextBox)flight.FindName("Transcript");
            if (!transcript.Text.Contains("模拟指令1：原地等待", StringComparison.Ordinal))
                throw new Exception("The real instructor entry did not issue via Core.");
            Submit("国航幺两三四 原地等待");
            if (transcript.Text.Contains("复诵正确", StringComparison.Ordinal))
                throw new Exception("Issue evidence cannot double as readback approval.");
            Operate(InstructorAction.RecheckReadback);
            Submit("国航幺两三四 原地等待");
            if (!transcript.Text.Contains("复诵正确", StringComparison.Ordinal))
                throw new Exception("Core did not accept an independently reviewed readback.");
            Click(flight, "EndButton");
            flight.Close();

            Environment.SetEnvironmentVariable(separate, "1");
            Click(main, "OpenTraining");
            flight = main.OwnedWindows.OfType<FlightWindow>().Single();
            station = flight.OwnedWindows.OfType<InstructorStation>().Single();
            pilot = (ComboBox)flight.FindName("Pilot");
            Click(flight, "StartButton");
            var receiver = flight.OwnedWindows.OfType<ReceiverStation>().Single();
            if (!((TextBox)flight.FindName("Transcript")).Text.Contains("未接入独立航路审核服务", StringComparison.Ordinal))
                throw new Exception("Missing route services must be visible without manufacturing a clearance.");
            if (((ComboBox)station.FindName("Operation")).Items.Contains(InstructorAction.Accept))
                throw new Exception("Issuing instructor can still act as receiving station.");
            flight.Publish(new(DateTimeOffset.UtcNow, true, 50, 0, 0)
                { Simulator = new(1, "A320", "Synthetic A320") });
            Click(station, "RefreshFrame");
            Submit("正在推出");
            Click(station, "RefreshFrame");
            if (!((Button)receiver.FindName("Accept")).IsEnabled ||
                ((Button)receiver.FindName("Complete")).IsEnabled)
                throw new Exception("The active handoff did not reach the receiving console.");
            ((ComboBox)receiver.FindName("Actor")).SelectedItem = ControllerPosition.Ground;
            Click(receiver, "Accept");
            Click(station, "RefreshFrame");
            if (!((Button)receiver.FindName("Complete")).IsEnabled)
                throw new Exception("Separate receiver acceptance was not observed.");
            ((ComboBox)receiver.FindName("Actor")).SelectedItem = ControllerPosition.Ground;
            Click(receiver, "Complete");
            Click(station, "RefreshFrame");
            if (!((TextBlock)receiver.FindName("Situation")).Text.Contains("Owner: Ground", StringComparison.Ordinal))
                throw new Exception("Core did not transfer to Ground after separate confirmation.");
            Click(flight, "EndButton");
            if (receiver.IsVisible) throw new Exception("Receiver survived the flight.");
            flight.Close();

            // Registration is not evidence. The configured pair must remain inactive
            // without a matching imported navigation snapshot and primary aircraft.
            Click(main, "OpenTraining");
            flight = main.OwnedWindows.OfType<FlightWindow>().Single();
            var issuer = new RouteProbe();
            var reviewer = new RouteProbe();
            try
            {
                flight.RegisterReviewedRouteServices(issuer, issuer);
                throw new Exception("The issuer was allowed to approve its own route.");
            }
            catch (ArgumentException) { }
            flight.RegisterReviewedRouteServices(issuer, reviewer);
            Click(flight, "StartButton");
            try
            {
                flight.RegisterReviewedRouteServices(new RouteProbe(), new RouteProbe());
                throw new Exception("Route service substitution during a flight.");
            }
            catch (InvalidOperationException) { }
            station = flight.OwnedWindows.OfType<InstructorStation>().Single();
            receiver = flight.OwnedWindows.OfType<ReceiverStation>().Single();
            flight.Publish(new(DateTimeOffset.UtcNow, true, 50, 0, 0)
                { Simulator = new(1, "A320", "Synthetic A320") });
            Click(station, "RefreshFrame");
            var log = ((TextBox)flight.FindName("Transcript")).Text;
            if (!log.Contains("航路许可暂缓", StringComparison.Ordinal) ||
                log.Contains("未接入独立航路审核服务", StringComparison.Ordinal) ||
                log.Contains("模拟指令", StringComparison.Ordinal) || issuer.Calls != 0 || reviewer.Calls != 0)
                throw new Exception("Registered providers must not replace missing navigation evidence.");
            Click(flight, "EndButton");
            if (receiver.IsVisible) throw new Exception("Reviewed flight retained a live receiver.");
            flight.Close();
            Console.WriteLine("PASS: supervised route pair isolation and missing-navigation refusal.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(setting, saved);
            Environment.SetEnvironmentVariable(separate, savedSeparate);
            main.Close();
        }
    }

    private sealed class RouteProbe : ISimulationRouteAuthority, ISimulationRouteReviewer
    {
        public int Calls { get; private set; }
        public RouteOrder? Authorize(RouteCheck check) { Calls++; return null; }
        public RouteProof? Review(RouteCheck check) { Calls++; return null; }
    }
}
