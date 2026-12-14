using Microsoft.Office.Uc;
using Microsoft.Win32;
using StaffMap;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Input;
using System.Windows.Interop;

internal static partial class StaffMapChecks
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private sealed class InterfaceProxy<T> : RealProxy
    {
        public readonly Dictionary<string, Delegate> Events = new Dictionary<string, Delegate>();
        public Func<IMethodCallMessage, object> Call;
        public string FailedEvent;
        public Exception EventFailure;
        public T Instance { get { return (T)GetTransparentProxy(); } }

        public InterfaceProxy() : base(typeof(T)) { }

        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            try
            {
                if (call.MethodName == FailedEvent)
                    throw EventFailure ?? new COMException("The provider event is unavailable.");
                object result = null;
                if (call.MethodName.StartsWith("add_") || call.MethodName.StartsWith("remove_"))
                {
                    bool adding = call.MethodName.StartsWith("add_");
                    string name = call.MethodName.Substring(adding ? 4 : 7);
                    Delegate current;
                    Events.TryGetValue(name, out current);
                    Events[name] = adding ? Delegate.Combine(current, (Delegate)call.Args[0]) :
                        Delegate.Remove(current, (Delegate)call.Args[0]);
                }
                else if (Call != null) result = Call(call);
                return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
            }
            catch (Exception exception) { return new ReturnMessage(exception, call); }
        }

        public void Raise(string name, params object[] arguments)
        {
            Delegate handler;
            if (Events.TryGetValue(name, out handler)) handler?.DynamicInvoke(arguments);
        }
    }

    private sealed class ProviderFixture
    {
        public readonly InterfaceProxy<UCOfficeIntegration> Integration = new InterfaceProxy<UCOfficeIntegration>();
        public readonly InterfaceProxy<LyncClient> Client = new InterfaceProxy<LyncClient>();
        public readonly InterfaceProxy<ContactManager> Manager = new InterfaceProxy<ContactManager>();
        public readonly InterfaceProxy<ContactSubscription> Subscription = new InterfaceProxy<ContactSubscription>();
        public readonly Dictionary<string, InterfaceProxy<Contact>> Contacts =
            new Dictionary<string, InterfaceProxy<Contact>>(StringComparer.OrdinalIgnoreCase);
        public int Subscribed;
        public int Unsubscribed;
        public int Added;
        public object Availability = 3500;
        public string Activity = "Available";
        public string ActivityId;
        public object IdleStartTime;
        public int IdleReads;
        public bool SubscribedToIdle;
        public bool SubscribedToActivityId;
        public bool RejectIdleSubscription;
        public bool Fail;
        public bool FailActivity;
        public bool Minimal;
        public ClientState State = ClientState.ucClientStateSignedIn;
        public string FailedAddress;

        public ProviderFixture()
        {
            Integration.Call = call => call.MethodName == "GetAuthenticationInfo" ?
                (object)"<authenticationinfo>" : Client.Instance;
            Client.Call = call => call.MethodName == "get_State" ?
                (object)State : Manager.Instance;
            Manager.Call = call =>
            {
                if (Fail || (call.MethodName == "GetContactByUri" && (string)call.Args[0] == FailedAddress))
                    throw new COMException("The client is unavailable.");
                if (call.MethodName == "CreateSubscription") return Subscription.Instance;
                string uri = ((string)call.Args[0]).ToLowerInvariant();
                InterfaceProxy<Contact> contact;
                if (!Contacts.TryGetValue(uri, out contact))
                {
                    contact = new InterfaceProxy<Contact>();
                    if (Minimal)
                    {
                        contact.FailedEvent = "add_OnContactInformationChanged";
                        contact.EventFailure = new InvalidCastException("No contact event interface.");
                    }
                    contact.Call = request =>
                    {
                        if (request.MethodName == "get_Uri" && Minimal) throw new NotImplementedException();
                        if (request.MethodName == "get_Uri") return uri;
                        var field = (ContactInformationType)request.Args[0];
                        if (field == ContactInformationType.ucPresenceAvailability)
                        {
                            if (Availability is Exception unavailable) throw unavailable;
                            return Availability;
                        }
                        if (field == ContactInformationType.ucPresenceIdleStartTime)
                        {
                            IdleReads++;
                            if (IdleStartTime is Exception failure) throw failure;
                            return IdleStartTime;
                        }
                        if (field == ContactInformationType.ucPresenceActivityId) return ActivityId;
                        if (FailActivity) throw new COMException("Activity is unavailable.");
                        return Activity;
                    };
                    Contacts.Add(uri, contact);
                }
                return contact.Instance;
            };
            Subscription.Call = call =>
            {
                if (Minimal) throw new NotImplementedException();
                if (call.MethodName == "Subscribe")
                {
                    var fields = (ContactInformationType[])call.Args[1];
                    bool idle = fields.Contains(ContactInformationType.ucPresenceIdleStartTime);
                    if (idle && RejectIdleSubscription) throw new NotImplementedException();
                    SubscribedToIdle = idle;
                    SubscribedToActivityId = fields.Contains(ContactInformationType.ucPresenceActivityId);
                    Subscribed++;
                }
                if (call.MethodName == "Unsubscribe") Unsubscribed++;
                if (call.MethodName == "AddContact") Added++;
                return null;
            };
        }
    }

    private static void Complete(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var dispatcher = Dispatcher.CurrentDispatcher;
            task.ContinueWith(result => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private static void DrainPresenceEvents()
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
    }

    private static void CheckAwayDuration(OfficePresence.Provider registration)
    {
        DateTime now = DateTime.UtcNow;
        var provider = new ProviderFixture
        {
            Availability = 15500, Activity = "Away",
            IdleStartTime = DateTime.SpecifyKind(now.AddMinutes(-17), DateTimeKind.Unspecified)
        };
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration,
            id => provider.Integration.Instance, () => now))
        {
            var people = new[] { User("Alex", "Company", "North"), User("Alex", "Company", "North") };
            Complete(presence.UpdateAsync(people));
            Require(!provider.SubscribedToIdle && provider.IdleReads == 0 && people[0].AwayDurationText == null,
                "Away duration requests idle information while disabled.");
            var contact = provider.Contacts.Values.Single();
            var handler = contact.Events["OnContactInformationChanged"];
            provider.FailedAddress = people[0].InstantMessageAddress;
            Complete(presence.UpdateAsync(people, true));
            Require(provider.SubscribedToIdle && provider.IdleReads == 1 && people.All(user =>
                user.AwayDurationText == "Away 17 min" && user.PresenceText == "Away (17 min)"),
                "An existing idle period is not shown for all instances of the contact.");

            // Polls and events update elapsed time even when availability and activity stay the same.
            provider.IdleStartTime = now.AddMinutes(-135).ToLocalTime();
            Complete(presence.UpdateAsync(people, true));
            Require(people[0].AwayDurationText == "Away 2h 15m", "Polling leaves the previous duration visible.");
            provider.IdleStartTime = now.AddDays(-3).AddHours(-4);
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(people[0].AwayDurationText == "Away 3d 4h",
                "A contact event leaves the previous duration visible.");
            foreach (object missing in new object[] { null, DateTime.FromOADate(0), "unknown",
                now.AddHours(1), new COMException() })
            {
                provider.IdleStartTime = missing;
                Complete(presence.UpdateAsync(people, true));
                Require(people[0].AwayDurationText == "Away 3d 4h",
                    "A temporary missing timestamp loses the known start of a continuous away period.");
            }

            // Teams can publish away without an idle timestamp or with just the activity string.
            provider.Availability = 3500;
            provider.Activity = "Available";
            Complete(presence.UpdateAsync(people, true));
            provider.Availability = 0;
            provider.Activity = "Away";
            Complete(presence.UpdateAsync(people));
            for (int minute = 0; minute < 12; minute++)
            {
                now = now.AddMinutes(1);
                Complete(presence.UpdateAsync(people));
            }
            Complete(presence.UpdateAsync(people, true));
            Require(people.All(user => user.AwayDurationText == "Away 12 min" &&
                user.PresenceText == "Away (12 min)"), "The elapsed time is missing when Teams omits its timestamp.");
            provider.Availability = new NotImplementedException();
            now = now.AddMinutes(1);
            Complete(presence.UpdateAsync(people, true));
            now = now.AddMinutes(1);
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(people[0].AwayDurationText == "Away 14 min",
                "Observed time stops when the provider supports only the activity read.");
            foreach (object timestamp in new object[] { now.AddMinutes(-42).ToString("O"),
                now.AddMinutes(-42).AddSeconds(-1).ToOADate() })
            {
                provider.IdleStartTime = timestamp;
                Complete(presence.UpdateAsync(people, true));
                Require(people[0].AwayDurationText == "Away 42 min", "A reported Office timestamp is ignored.");
            }
            provider.Activity = "";
            Complete(presence.UpdateAsync(people, true));
            provider.Availability = 15500;
            provider.IdleStartTime = null;
            Complete(presence.UpdateAsync(people, true));
            Require(people[0].AwayDurationText == "Away <1 min",
                "A new away period includes time when presence was unknown.");

            // Exercise provider range endpoints with no activity text to supply the fallback label.
            provider.Activity = "";
            provider.IdleStartTime = now.AddMinutes(-17);
            void CheckRange(int first, int last, string status, string brush)
            {
                bool away = status == "Away";
                foreach (int value in new[] { first, last })
                {
                    provider.Availability = value;
                    int previousReads = provider.IdleReads;
                    Complete(presence.UpdateAsync(people, true));
                    Require(people[0].PresenceText == (away ? "Away (17 min)" : status) &&
                        people[0].AwayDurationText == (away ? "Away 17 min" : null) &&
                        people[0].PresenceBrush == Application.Current.FindResource(brush) &&
                        provider.IdleReads == previousReads + (away ? 1 : 0),
                        "Incorrect status, indicator or idle lookup for availability " + value + ".");
                }
            }
            CheckRange(0, 2999, "Status Unavailable", "ChartUnavailableBrush");
            CheckRange(3000, 4499, "Available", "ChartAvailableBrush");
            CheckRange(4500, 5999, "Away", "ChartAwayBrush");
            CheckRange(6000, 7499, "Busy", "ChartBusyBrush");
            CheckRange(7500, 8999, "Busy", "ChartBusyBrush");
            CheckRange(9000, 11999, "Do Not Disturb", "ChartBusyBrush");
            CheckRange(12000, 17999, "Away", "ChartAwayBrush");
            CheckRange(18000, int.MaxValue, "Offline", "ChartUnavailableBrush");

            // Leaving the away state, switching off the option and disconnecting each clear the label.
            provider.Availability = 15500;
            provider.IdleStartTime = now;
            provider.FailActivity = true;
            Complete(presence.UpdateAsync(people, true));
            Require(people[0].PresenceText == "Away (<1 min)", "A missing activity hides a valid idle start time.");
            int reads = provider.IdleReads;
            provider.Availability = 18500;
            Complete(presence.UpdateAsync(people, true));
            Require(provider.IdleReads == reads && people[0].AwayDurationText == null &&
                people[0].PresenceText == "Offline", "An offline contact retains or requests an away duration.");
            provider.Availability = 5000;
            Complete(presence.UpdateAsync(people, true));
            Complete(presence.UpdateAsync(people));
            Require(!provider.SubscribedToIdle && people[0].PresenceText == "Away" &&
                people[0].AwayDurationText == null,
                "Switching off away duration leaves the elapsed time visible.");
            Require(provider.Added == 1 && provider.Unsubscribed == 0 &&
                ReferenceEquals(handler, contact.Events["OnContactInformationChanged"]),
                "Toggling away duration replaces a known contact, its subscription or its event handler.");
            provider.RejectIdleSubscription = true;
            int subscribed = provider.Subscribed;
            Complete(presence.UpdateAsync(people, true));
            Require(provider.Subscribed == subscribed + 1 && !provider.SubscribedToIdle &&
                people[0].AwayDurationText == "Away <1 min", "Rejecting idle subscriptions also loses basic presence.");
            presence.Disconnect();
            Require(people.All(user => user.AwayDurationText == null && user.PresenceText == "Status Unavailable"),
                "Disconnecting the provider leaves stale away durations.");

            // A toggle during contact lookup must apply to contacts on both sides of the dispatcher yield.
            provider.RejectIdleSubscription = provider.FailActivity = false;
            var team = Enumerable.Range(0, 75).Select(index => User("Member " + index, "Company", "North")).ToArray();
            int previousAdds = provider.Added;
            Task loading = presence.UpdateAsync(team);
            Complete(presence.UpdateAsync(team, true));
            Complete(loading);
            Require(provider.SubscribedToIdle && provider.Added == previousAdds + team.Length &&
                team.All(user => user.AwayDurationText != null),
                "Changing fields during setup duplicates contacts or restores the previous preference.");

            // A temporary subscription failure must recover even when the contact list stays the same.
            presence.Disconnect();
            provider.Subscription.FailedEvent = "AddContact";
            int previousSubscriptions = provider.Subscribed;
            Complete(presence.UpdateAsync(team, true));
            provider.Subscription.FailedEvent = null;
            previousAdds = provider.Added;
            Complete(presence.UpdateAsync(team, true));
            Require(provider.Subscribed == previousSubscriptions + 1 && provider.Added == previousAdds + team.Length,
                "A failed subscription permanently stops live updates for unchanged contacts.");
        }
    }

    private static void CheckNativeSkypePresence(OfficePresence.Provider registration)
    {
        // The native Skype SDK requests the client directly and reads the signed-in user's contact manager.
        var skype = new ProviderFixture();
        skype.Integration.Call = call =>
        {
            if (call.MethodName == "GetAuthenticationInfo") return "";
            if (call.MethodName == "GetInterface" && (string)call.Args[0] == "15.0.0.0" &&
                (OIInterface)call.Args[1] == OIInterface.oiInterfaceILyncClient) return skype.Client.Instance;
            throw new NotImplementedException();
        };
        skype.Client.Call = call => call.MethodName == "get_State" ? (object)skype.State :
            call.MethodName == "get_ContactManager" ? skype.Manager.Instance : null;
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration,
            id => id == registration.ClassId ? skype.Integration.Instance : null))
        {
            var person = User("Skype Contact", "Company", "North");
            var members = new[] { person };
            var individual = new OrgIndividual(person);
            Layout(individual, 900, 30);
            var dot = Descendants<System.Windows.Shapes.Ellipse>(individual).Single();
            Require(dot.Visibility == Visibility.Hidden, "A contact without presence data has a status dot.");
            Complete(presence.UpdateAsync(members));
            Require(skype.Subscribed == 1 && skype.SubscribedToActivityId &&
                dot.Visibility == Visibility.Visible &&
                dot.Fill == Application.Current.FindResource("ChartAvailableBrush"),
                "A signed-in native Skype contact has a gray presence indicator. " + presence.StatusDetails);

            // Skype can expose a standard activity token alongside a localized label without a numeric value.
            skype.Availability = new COMException("Numeric availability is unavailable.");
            skype.ActivityId = "in-a-meeting";
            skype.Activity = "En réunion";
            var contact = skype.Contacts.Values.Single();
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(dot.Fill == Application.Current.FindResource("ChartBusyBrush") &&
                person.PresenceText == skype.Activity,
                "A localized Skype meeting reported by a contact event has a gray indicator.");
            skype.ActivityId = null;
            skype.Activity = "Available";
            Complete(presence.UpdateAsync(members));
            Require(dot.Fill == Application.Current.FindResource("ChartAvailableBrush"),
                "A Skype contact reporting only the Available activity has a gray indicator.");
            skype.ActivityId = "be-right-back";
            skype.Activity = null;
            Complete(presence.UpdateAsync(members, true));
            Require(dot.Fill == Application.Current.FindResource("ChartAwayBrush") && person.AwayDurationText != null,
                "A Skype contact reporting only a temporary away token has no away indicator.");
            skype.Availability = 18500;
            skype.ActivityId = "online";
            skype.Activity = "Offline";
            Complete(presence.UpdateAsync(members));
            Require(dot.Fill == Application.Current.FindResource("ChartUnavailableBrush") &&
                dot.Visibility == Visibility.Visible && person.PresenceText == "Offline",
                "A stale Skype activity token overrides an explicit offline status.");
            skype.Availability = null;
            skype.ActivityId = "custom-activity";
            skype.Activity = null;
            Complete(presence.UpdateAsync(members));
            Require(dot.Fill == Application.Current.FindResource("ChartUnavailableBrush") &&
                dot.Visibility == Visibility.Hidden && person.PresenceText == "Status Unavailable",
                "An unknown Skype activity shows a status dot.");
            skype.State = ClientState.ucClientStateSignedOut;
            Complete(presence.UpdateAsync(members));
            Require(presence.StatusDetails.Contains("Sign in") && skype.Unsubscribed == 1,
                "A signed-out native Skype session is still supplying presence.");
        }
    }

    private static void CheckSkypeDiscovery()
    {
        // Exercise both Windows registry views without touching the user's Office registration.
        string path = @"Software\StaffMap-PresenceCheck-" + Guid.NewGuid().ToString("N");
        bool skypeRunning = true;
        OfficePresence.Provider Discover() =>
            OfficePresence.DiscoverProvider(path, name => name == "lync.exe" && skypeRunning);
        try
        {
            using (var providers = Registry.CurrentUser.CreateSubKey(path))
            using (var lync = providers.CreateSubKey("Lync"))
            {
                var implicitSkype = Discover();
                Require(implicitSkype.Name == "Lync" && implicitSkype.Problem == null &&
                    implicitSkype.ClassId == typeof(UCOfficeIntegrationClass).GUID,
                    "A running Skype client needs an Office default to supply presence.");
                providers.SetValue("DefaultIMApp", "Lync");
                lync.SetValue("UpAndRunning", 0);
                var selected = Discover();
                Require(selected.Problem == null && selected.DisplayName == "Skype for Business",
                    "A stale Office readiness value blocks the running Skype client.");
                CheckNativeSkypePresence(selected);
                var registeredId = Guid.NewGuid();
                lync.SetValue("GUID", registeredId.ToString("B"));
                var registeredSkype = Discover();
                Require(registeredSkype.ClassId == registeredId, "Skype's registered Office class was ignored.");
                CheckNativeSkypePresence(registeredSkype);
                CheckSkypeAdapterFallback(registeredSkype);
                lync.SetValue("UpAndRunning", 2);
                skypeRunning = false;
                Require(Discover().Problem.Contains("not running"), "A stale Office entry can start a stopped Skype.");
                providers.DeleteValue("DefaultIMApp");
                Require(Discover().Problem.Contains("No chat app"), "A stopped Skype client is selected by default.");
                skypeRunning = true;
                providers.SetValue("DefaultIMApp", "MsTeams");
                var teams = Discover();
                Require(teams.Name == "MsTeams" && teams.Problem != null,
                    "Detecting Skype overrides the explicitly selected Teams provider.");
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(path, false); }
    }

    private static void CheckSkypeAdapterFallback(OfficePresence.Provider registration)
    {
        var native = new ProviderFixture();
        var adapter = new ProviderFixture();
        adapter.Integration.Call = call => null;
        var activated = new List<Guid>();
        bool denied = false;
        var nativeId = typeof(UCOfficeIntegrationClass).GUID;
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration, id =>
        {
            activated.Add(id);
            if (id == nativeId) return native.Integration.Instance;
            if (denied) throw new UnauthorizedAccessException();
            return adapter.Integration.Instance;
        }))
        {
            var people = new[] { User("Native Skype Contact", "Company", "North") };
            Complete(presence.UpdateAsync(people));
            Complete(presence.UpdateAsync(people));
            Require(people[0].PresenceText == "Available" && native.Subscribed == 1 &&
                activated.SequenceEqual(new[] { registration.ClassId, nativeId }),
                "An unusable Skype Office adapter prevents or repeatedly reconnects native presence.");
            presence.Disconnect();
            activated.Clear();
            denied = true;
            Complete(presence.UpdateAsync(people));
            Require(activated.SequenceEqual(new[] { registration.ClassId }) &&
                presence.StatusDetails.Contains("80070005"),
                "Access denial on the registered Skype adapter triggered a native fallback.");
        }
    }

    private static void CheckOfficeInterfaceVersions(OfficePresence.Provider registration)
    {
        const string current = "15.0.0.0", previous = "14.0.0.0";
        var office = new ProviderFixture();
        var requests = new List<string>();
        string supported = current, advertised = null;
        COMException failure = null;
        office.Integration.Call = call =>
        {
            string version = (string)call.Args[0];
            if (call.MethodName == "GetAuthenticationInfo")
                return version == advertised ? "<authenticationinfo>" : "<authenticationinfo/>";
            requests.Add(version);
            if (failure != null) throw failure;
            if (supported == null) return null;
            if (version != supported) throw new ArgumentException("Unsupported Office version.");
            return office.Client.Instance;
        };
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration,
            id => office.Integration.Instance))
        {
            var people = new[] { User("Office Contact", "Company", "North") };
            void Reconnect()
            {
                presence.Disconnect();
                requests.Clear();
                Complete(presence.UpdateAsync(people));
            }

            // A usable current interface can have a different marker. An older provider can advertise its version.
            Reconnect();
            Require(people[0].PresenceText == "Available" && requests.SequenceEqual(new[] { current }),
                "An Office provider's marker prevented reading its working presence interface.");
            advertised = supported = previous;
            Reconnect();
            Require(people[0].PresenceText == "Available" && requests.SequenceEqual(new[] { previous }),
                "Staff Map requested the wrong interface version from a legacy Office provider.");
            advertised = null;
            Reconnect();
            Require(people[0].PresenceText == "Available" && requests.SequenceEqual(new[] { current, previous }),
                "Staff Map could not use an unadvertised legacy presence interface.");

            // The status must distinguish a missing interface from a provider that explicitly denies access.
            supported = null;
            Reconnect();
            Require(people[0].PresenceText == "Status Unavailable" && presence.StatusDetails.Contains("0x80004002") &&
                presence.StatusDetails.Contains(registration.Name) &&
                presence.StatusDetails.Contains(registration.ClassId.ToString("B")),
                "A missing presence interface does not identify the Office provider and interface error.");
            failure = new COMException("Access to presence was denied.", unchecked((int)0x80070005));
            Reconnect();
            Require(requests.SequenceEqual(new[] { current }) && presence.StatusDetails.Contains("0x80070005") &&
                presence.StatusDetails.Contains(failure.Message), "Version probing hid a provider access failure.");
        }
    }

    private static void CheckTeamsRecovery(OfficePresence.Provider registration)
    {
        var teams = new ProviderFixture();
        DateTime now = DateTime.UtcNow;
        int connections = 0;
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration, id =>
        {
            connections++;
            return teams.Integration.Instance;
        }, () => now))
        {
            var people = new[] { User("Jordan", "Example", "North"), User("Alex", "Example", "South") };
            var rates = new List<ContactSubscriptionRefreshRate>();
            var subscribe = teams.Subscription.Call;
            bool lowOnly = false;
            string published = "Available";
            teams.Subscription.Call = call =>
            {
                if (call.MethodName == "Subscribe")
                {
                    var rate = (ContactSubscriptionRefreshRate)call.Args[0];
                    rates.Add(rate);
                    if (lowOnly && rate == ContactSubscriptionRefreshRate.ucSubscriptionFreshnessHigh)
                        throw new NotSupportedException();
                    teams.Activity = published;
                    teams.Availability = published == "Busy" ? 6500 : 3500;
                }
                return subscribe(call);
            };
            void Poll() => Complete(presence.UpdateAsync(people));
            Poll();
            Require(rates.Single() == ContactSubscriptionRefreshRate.ucSubscriptionFreshnessHigh &&
                people.All(person => person.PresenceText == "Available"), "Teams did not receive a live subscription.");

            // A provider that silently drops its subscription returns cached data until it is renewed.
            published = "Busy";
            lowOnly = true;
            for (int tick = 0; tick < 20; tick++)
            {
                now = now.AddSeconds(15);
                Poll();
            }
            Require(teams.Subscribed == 2 && rates.Last() == ContactSubscriptionRefreshRate.ucSubscriptionFreshnessLow &&
                people.All(person => person.PresenceText == "Busy") && connections == 1,
                "Silent subscription loss or an unsupported refresh rate leaves cached Teams presence visible.");

            // A dead contact object can coexist with a healthy signed-in client and healthy neighbors.
            string address = people[0].InstantMessageAddress;
            var stale = teams.Contacts[address];
            var lateContact = stale.Events["OnContactInformationChanged"];
            var disconnected = new COMException("The contact object disconnected.", unchecked((int)0x80010108));
            stale.Call = call => throw disconnected;
            teams.Contacts.Remove(address);
            stale.Raise("OnContactInformationChanged", stale.Instance, null);
            DrainPresenceEvents();
            Require(people[0].PresenceText == "Status Unavailable" && people[1].PresenceText == "Busy" &&
                stale.Events["OnContactInformationChanged"] == null && teams.Unsubscribed == 0,
                "A broken contact interrupts presence for healthy neighbors.");
            Poll();
            lateContact.DynamicInvoke(stale.Instance, null);
            DrainPresenceEvents();
            Require(teams.Contacts.ContainsKey(address) && people.All(person => person.PresenceText == "Busy") &&
                connections == 1, "A failed Teams contact is never replaced or a stale event overwrites recovery.");

            // A client can reuse its COM objects after a restart and deliver shutdown from the preceding session.
            var lateShutdown = teams.Integration.Events["OnShuttingDown"];
            foreach (var contact in teams.Contacts.Values) contact.Call = call => throw disconnected;
            teams.Contacts.Clear();
            Poll();
            Require(presence.Status == "Presence Unavailable" && presence.StatusDetails.Contains("80010108") &&
                people.All(person => person.PresenceText == "Status Unavailable"), "A dead client stays connected.");
            Poll();
            lateShutdown.DynamicInvoke();
            teams.Client.Raise("OnStateChanged", null, null);
            DrainPresenceEvents();
            Require(connections == 2 && people.All(person => person.PresenceText == "Busy"),
                "A queued shutdown or a signed-in notification disconnects the recovered session.");

            // The client has signed in again by the time an old state notification reaches the dispatcher.
            published = "Available";
            var signIn = new InterfaceProxy<ClientStateChangedEventData>();
            signIn.Call = call => ClientState.ucClientStateSignedOut;
            teams.Client.Raise("OnStateChanged", null, signIn.Instance);
            DrainPresenceEvents();
            Poll();
            Require(connections == 2 && people.All(person => person.PresenceText == "Available"),
                "A new sign-in keeps the previous session's cached presence subscription.");

            // Force a new session after sleep even if the old proxy still reports signed-in and returns cached data.
            teams = new ProviderFixture { Activity = "Away", Availability = 15500 };
            now = now.AddHours(1);
            Poll();
            Require(connections == 3 && teams.Subscribed == 1 && people.All(person => person.PresenceText == "Away"),
                "Resuming after a polling gap retains the old Teams session.");
            var previousContact = teams.Contacts[address];
            people[0].SipAddress = "sip:new-address@example.test";
            Poll();
            Require(teams.Contacts.ContainsKey(people[0].SipAddress) &&
                previousContact.Events["OnContactInformationChanged"] == null,
                "Editing a person's address in place keeps receiving someone else's presence.");
            teams.State = ClientState.ucClientStateSignedOut;
            teams.Client.Raise("OnStateChanged", null, null);
            DrainPresenceEvents();
            Require(people.All(person => person.PresenceText == "Status Unavailable"),
                "A signed-out Teams client leaves the last known presence on screen.");
        }
    }

    private static void CheckContactCards()
    {
        bool nativeCard = true;
        var opened = new List<UserStruct>();
        Rect bounds = Rect.Empty;
        WithWindow(window =>
        {
            window.Show();
            var document = MergerFixture();
            document.People.First().Email = "alice@example.test";
            Complete(ImportFixture(window, document));
            Click(window, "oExpandAll");
            window.UpdateLayout();
            var canvas = (Canvas)window.FindName("oCanvas");
            var people = Descendants<OrgIndividual>(canvas).ToArray();
            var existing = people.First(person => person.UserStructSource.CanEmail);
            var vacancy = people.First(person => person.UserStructSource.IsVacant);
            var user = existing.UserStructSource;
            var parent = (Panel)existing.Parent;
            int chats = 0;
            var row = new OrgIndividual(user, contacts => chats++);
            parent.Children.Insert(parent.Children.IndexOf(existing), row);
            parent.Children.Remove(existing);
            window.UpdateLayout();
            row.BringIntoView();
            DrainPresenceEvents();
            var name = (TextBlock)row.FindName("oDisplayName");
            var timer = (DispatcherTimer)WindowField("contactClickTimer").GetValue(window);
            var details = (Popup)window.FindName("oContactDetails");
            void MouseEvent(UIElement source, RoutedEvent routedEvent, int count = 1)
            {
                var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = routedEvent };
                typeof(MouseButtonEventArgs).GetProperty("ClickCount").SetValue(args, count);
                source.RaiseEvent(args);
            }
            void Press(UIElement source, int count = 1) => MouseEvent(source, Mouse.PreviewMouseDownEvent, count);
            void Release(UIElement source) => MouseEvent(source, Mouse.PreviewMouseUpEvent);
            void WaitForClick() => Complete(Task.Delay(timer.Interval + TimeSpan.FromMilliseconds(80)));

            // An editable person's name receives the release while the chart tracks a possible drag.
            Press(name);
            name.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = Mouse.PreviewMouseMoveEvent });
            Release(name);
            WaitForClick();
            Require(opened.SequenceEqual(new[] { user }) && chats == 0 && !details.IsOpen &&
                bounds.Contains(row.PointToScreen(new Point(row.ActualWidth / 2, row.ActualHeight / 2))),
                "A single click did not open exactly one native card beside the selected name.");

            // A scroll during the double-click delay must cancel the request before either card can open.
            var scroll = (ScrollViewer)window.FindName("oScrollViewer");
            var zoom = (Slider)window.FindName("oSlider");
            double minHeight = canvas.MinHeight;
            canvas.MinHeight = canvas.ActualHeight + 3 * scroll.ViewportHeight / zoom.Value;
            row.BringIntoView();
            window.UpdateLayout();
            DrainPresenceEvents();
            double originalOffset = scroll.VerticalOffset;
            Press(name);
            Release(name);
            Require(timer.IsEnabled, "The scroll check did not start a contact-card request.");
            scroll.ScrollToBottom();
            window.UpdateLayout();
            WaitForClick();
            Require(scroll.VerticalOffset > originalOffset && opened.Count == 1 && !details.IsOpen,
                "Scrolling away from a person opened a pending contact card.");
            canvas.MinHeight = minHeight;
            scroll.ScrollToVerticalOffset(originalOffset);
            window.UpdateLayout();
            DrainPresenceEvents();

            // A double-click opens only chat. Off-row releases, lost capture and vacancies do not open a card.
            Press(name);
            Release(name);
            Press(name, 2);
            Release(name);
            Require(chats == 1 && !timer.IsEnabled, "Double-clicking a person also requested a contact card.");
            Press(name);
            Release(vacancy);
            Require(!timer.IsEnabled, "Releasing on a different row requested a contact card.");
            Press(name);
            Mouse.Capture(null);
            Release(name);
            Press(vacancy);
            Release(vacancy);
            WaitForClick();
            Require(chats == 1 && opened.Count == 1, "A chat, canceled drag or vacancy opened a contact card.");

            nativeCard = false;
            Press(name);
            Release(name);
            WaitForClick();
            Require(details.IsOpen && details.DataContext == user && details.PlacementTarget == row &&
                Descendants<TextBlock>(details.Child).Any(text => text.Text == user.NameText) &&
                Descendants<TextBlock>(details.Child).Any(text => text.Text.Contains(user.Email)),
                "When Office was unavailable, the chart did not display the selected person's details.");
            Press(vacancy);
            Release(vacancy);
            Require(!details.IsOpen, "Clicking elsewhere left the previous person's card open.");

            // Outline names open the same card and retain a separate action for Person Focus.
            var layouts = (RibbonMenuButton)window.FindName("oMoreLayouts");
            var outline = layouts.Items.OfType<RibbonMenuItem>().Single(item => (string)item.Tag == "Outline");
            outline.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, outline));
            Click(window, "oExpandAll");
            window.UpdateLayout();
            var button = Descendants<Button>(canvas).First(item => (item.Tag as UserStruct)?.PositionId ==
                user.PositionId);
            button.BringIntoView();
            DrainPresenceEvents();

            // Cross the system drag distance and return to the same name without moving the desktop cursor.
            Press(button);
            var dragStart = WindowField("dragStart");
            var start = (Point)dragStart.GetValue(window);
            dragStart.SetValue(window, start + new Vector(SystemParameters.MinimumHorizontalDragDistance + 1, 0));
            button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = Mouse.PreviewMouseMoveEvent });
            dragStart.SetValue(window, start);
            Release(button);
            Require(!timer.IsEnabled && opened.Count == 2, "Returning a drag to its original name opened a card.");
            Press(button);
            Release(button);
            WaitForClick();
            Require(details.IsOpen && details.PlacementTarget == button && opened.Count == 3,
                "The outline did not open the contact card for its person.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            Require(details.IsOpen && opened.Count == 4, "Keyboard activation did not reopen the outline contact card.");
            button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(button),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Require(!details.IsOpen, "Escape did not dismiss the contact card.");
            button.ContextMenu.PlacementTarget = button;
            var focus = button.ContextMenu.Items.OfType<MenuItem>().Single();
            focus.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, focus));
            Require(((UserStruct)((ComboBox)window.FindName("oFocusPerson")).SelectedItem).PositionId == user.PositionId,
                "Person Focus is unavailable from an outline name.");
        }, (user, rectangle) =>
        {
            opened.Add(user);
            bounds = rectangle;
            return nativeCard;
        });
    }

    private static void CheckOfficePresence()
    {
        var teams = new ProviderFixture();
        var skype = new ProviderFixture();
        var registration = new OfficePresence.Provider
        {
            Name = "MsTeams", DisplayName = "Microsoft Teams", ClassId = Guid.NewGuid()
        };
        Guid teamsId = registration.ClassId;
        CheckSkypeDiscovery();
        CheckOfficeInterfaceVersions(registration);
        CheckAwayDuration(registration);
        CheckTeamsRecovery(registration);
        bool running = true;
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher,
            () => running ? registration : new OfficePresence.Provider
            {
                ClassId = registration.ClassId, Problem = registration.DisplayName + " is not running."
            },
            id => id == teamsId ? teams.Integration.Instance : skype.Integration.Instance))
        {
            var first = User("Alex Morgan", "Company", "North");
            var duplicate = User("Alex Morgan", "Company", "North");
            var members = new[] { first, duplicate };
            Complete(presence.UpdateAsync(members));
            Require(presence.Status.Contains("Teams"), "The Office Teams provider was not selected.");
            Require(teams.Subscribed == 1 && teams.Added == 1, "Duplicate people create duplicate subscriptions.");
            Require(first.PresenceText == "Available" && duplicate.PresenceText == "Available",
                "Presence does not update all instances of a person.");
            Complete(presence.UpdateAsync(members));
            Require(teams.Subscribed == 1, "An unchanged chart recreates its subscription.");
            var contact = teams.Contacts.Values.Single();
            teams.Availability = 6500;
            teams.Activity = "In A Meeting";
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(first.PresenceText == "In A Meeting" && first.PresenceBrush ==
                System.Windows.Application.Current.FindResource("ChartBusyBrush"),
                "A live contact event does not update the displayed presence.");
            var individual = new OrgIndividual(first);
            individual.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            teams.Availability = 3500;
            teams.Activity = "Available";
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(Descendants<System.Windows.Shapes.Ellipse>(individual).Single().Fill ==
                System.Windows.Application.Current.FindResource("ChartAvailableBrush"),
                "Live presence does not update the rendered indicator.");

            // A provider can return an invalid value while reconnecting; its event must not crash the UI.
            teams.Availability = "Unavailable";
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(first.PresenceText == "Status Unavailable",
                "An invalid provider event leaves stale availability visible.");
            teams.Availability = 3500;
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(first.PresenceText == "Available", "Presence does not recover after a malformed event.");

            // An optional activity label must not hide a valid availability value.
            teams.FailActivity = true;
            teams.Availability = 6500;
            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            DrainPresenceEvents();
            Require(first.PresenceText == "Busy" && first.PresenceBrush ==
                System.Windows.Application.Current.FindResource("ChartBusyBrush"),
                "An unavailable activity label erases valid presence.");
            teams.FailActivity = false;
            teams.Availability = 3500;

            contact.Raise("OnContactInformationChanged", contact.Instance, null);
            var replacement = User("Jordan Lee", "Company", "South");
            Complete(presence.UpdateAsync(new[] { replacement }));
            DrainPresenceEvents();
            Require(first.PresenceText == "Status Unavailable", "A queued event updates a detached chart.");
            Require(teams.Unsubscribed == 1 && contact.Events["OnContactInformationChanged"] == null,
                "Replacing a chart retains its contact subscription.");

            var delayedShutdown = teams.Integration.Events["OnShuttingDown"];
            registration = new OfficePresence.Provider
            {
                Name = "Lync", DisplayName = "Skype for Business SE", ClassId = Guid.NewGuid()
            };
            replacement.SipAddress = "sip:skype-alias@example.test";
            Complete(presence.UpdateAsync(new[] { replacement }));
            delayedShutdown.DynamicInvoke();
            DrainPresenceEvents();
            Require(presence.Status.Contains("Skype for Business SE") && skype.Subscribed == 1,
                "Changing the Office provider does not reconnect to Skype.");
            Require(skype.Contacts.ContainsKey(replacement.SipAddress),
                "The provider ignores the user's SIP identity.");
            running = false;
            Complete(presence.UpdateAsync(new[] { replacement }));
            Require(replacement.PresenceText == "Status Unavailable" && skype.Unsubscribed == 1,
                "Stopping the client leaves stale presence visible.");
            running = true;
            skype.Fail = true;
            Complete(presence.UpdateAsync(new[] { replacement }));
            Require(presence.Status == "Presence Unavailable" && presence.StatusDetails.Contains("0x80004005") &&
                presence.StatusDetails.Contains("The client is unavailable."),
                "A failure to resolve every contact loses its diagnostic.");
            skype.Fail = false;
            Complete(presence.UpdateAsync(new[] { replacement }));
            Require(skype.Subscribed == 2, "The provider does not recover after a client failure.");
            skype.FailedAddress = first.InstantMessageAddress;
            var partial = new[] { replacement, first };
            Complete(presence.UpdateAsync(partial));
            Require(replacement.PresenceText == "Available" && first.PresenceText == "Status Unavailable",
                "One failed contact prevents other presence updates.");
            int addedBeforeRetry = skype.Added;
            skype.FailedAddress = replacement.InstantMessageAddress;
            Complete(presence.UpdateAsync(partial, true));
            Require(first.PresenceText == "Available" && replacement.PresenceText == "Available" &&
                skype.SubscribedToIdle && skype.Added == addedBeforeRetry + 1,
                "Retrying a missing contact or changing fields discards a known contact.");
            skype.FailedAddress = null;
            var bulk = Enumerable.Range(0, 80)
                .Select(index => User("Person " + index, "Company", "North")).ToArray();
            Task pending = presence.UpdateAsync(bulk);
            Complete(presence.UpdateAsync(new[] { replacement }));
            Complete(pending);
            Require(bulk.All(user => user.PresenceText == "Status Unavailable") &&
                replacement.PresenceText == "Available", "Interrupted setup leaves a stale subscription.");
            skype.Integration.Raise("OnShuttingDown");
            DrainPresenceEvents();
            Require(replacement.PresenceText == "Status Unavailable", "Client shutdown leaves stale presence.");
        }
        Require(skype.Integration.Events.Values.All(handler => handler == null), "Integration events leak.");
        Require(skype.Contacts.Values.All(contact => contact.Events.Values.All(handler => handler == null)),
            "Contact events survive disconnecting the provider.");

        // Office providers may omit lifecycle events while supporting contact subscriptions.
        foreach (string eventName in new[] { "add_OnShuttingDown", "add_OnStateChanged" })
        {
            var optionalEvent = new ProviderFixture();
            optionalEvent.Integration.EventFailure = new InvalidCastException("No lifecycle event interface.");
            optionalEvent.Integration.FailedEvent = optionalEvent.Client.FailedEvent = eventName;
            using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration,
                id => optionalEvent.Integration.Instance))
            {
                var person = User("Optional Event", "Company", "North");
                Complete(presence.UpdateAsync(new[] { person }));
                Require(person.PresenceText == "Available" && optionalEvent.Subscribed == 1,
                    "An optional provider lifecycle event prevents presence: " + eventName);
                var contact = optionalEvent.Contacts.Values.Single();
                optionalEvent.Availability = 6500;
                optionalEvent.Activity = "Busy";
                contact.Raise("OnContactInformationChanged", contact.Instance, null);
                DrainPresenceEvents();
                Require(person.PresenceText == "Busy", "Contact events stop without provider lifecycle events.");
                optionalEvent.State = ClientState.ucClientStateSignedOut;
                Complete(presence.UpdateAsync(new[] { person }));
                Require(person.PresenceText == "Status Unavailable" && optionalEvent.Unsubscribed == 1 &&
                    presence.StatusDetails.Contains("Sign in"),
                    "Polling does not clear presence and explain sign-out without a lifecycle event.");
            }
            Require(optionalEvent.Integration.Events.Values.All(handler => handler == null) &&
                optionalEvent.Client.Events.Values.All(handler => handler == null),
                "Optional lifecycle event handlers survive disconnecting the provider.");
        }

        // Office requires only presence reads from a provider; contact identity, events, and subscriptions are optional.
        var minimal = new ProviderFixture { Minimal = true };
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration,
            id => minimal.Integration.Instance))
        {
            var person = User("Minimal Provider", "Company", "North");
            Complete(presence.UpdateAsync(new[] { person }));
            Require(person.PresenceText == "Available" && presence.Status != "Presence Unavailable",
                "A provider without contact URIs, events, or subscriptions cannot supply presence.");
            minimal.Availability = 6500;
            minimal.Activity = "Busy";
            Complete(presence.UpdateAsync(new[] { person }));
            Require(person.PresenceText == "Busy", "Presence is not polled when a provider raises no contact events.");
        }
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher,
            () => new OfficePresence.Provider { Name = "MsTeams", Problem = "MsTeams is not running." },
            id => { throw new InvalidOperationException("An unavailable provider was activated."); }))
        {
            Complete(presence.UpdateAsync(new UserStruct[0]));
            Require(presence.Status == "Presence Unavailable" && presence.StatusDetails.Contains("not running"),
                "A provider that cannot be used does not explain why.");
        }

        // Connection errors must remain visible when the short status stays unchanged.
        var connectionError = new COMException("The presence class is not registered.", unchecked((int)0x80040154));
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration,
            id => { throw connectionError; }))
        {
            int notifications = 0;
            presence.StatusChanged += (sender, args) => notifications++;
            Complete(presence.UpdateAsync(new UserStruct[0]));
            Require(presence.Status == "Presence Unavailable" && notifications > 0 &&
                presence.StatusDetails.Contains(connectionError.Message) && presence.StatusDetails.Contains("80040154"),
                "A COM activation failure does not expose its reason and error code.");
            connectionError = new COMException("The presence server is unavailable.", unchecked((int)0x800706BA));
            Complete(presence.UpdateAsync(new UserStruct[0]));
            Require(presence.StatusDetails.Contains(connectionError.Message) &&
                presence.StatusDetails.Contains("800706BA") && !presence.StatusDetails.Contains("80040154"),
                "A new connection failure leaves a stale diagnostic.");
        }
        var statusWindow = new MainWindow(false);
        try
        {
            var button = (System.Windows.Controls.Button)statusWindow.FindName("oPresenceStatus");
            var tooltip = (System.Windows.Controls.TextBlock)button.ToolTip;
            Require(tooltip.Text.Contains("register") && tooltip.Text.Contains("Office") &&
                tooltip.TextWrapping == System.Windows.TextWrapping.Wrap && tooltip.MaxWidth == 420 &&
                System.Windows.Automation.AutomationProperties.GetHelpText(button) == tooltip.Text,
                "Presence setup instructions are not readable or accessible in the status tooltip.");
        }
        finally { statusWindow.Close(); }

        var shutdown = new ProviderFixture();
        using (var presence = new OfficePresence(Dispatcher.CurrentDispatcher, () => registration,
            id => shutdown.Integration.Instance))
        {
            Complete(presence.UpdateAsync(new[] { User("Shutdown Contact", "Company", "North") }));
            shutdown.Client.FailedEvent = "remove_OnStateChanged";
            presence.Disconnect();
            Require(shutdown.Integration.Events["OnShuttingDown"] == null,
                "A failed client event cleanup retains the integration shutdown handler.");
        }

        var alice = User("Alice", "Company", "North");
        alice.SipAddress = "sip:alice.sip@example.test";
        var bob = User("Bob", "Company", "North");
        var automation = new InterfaceProxy<IAutomation>();
        var chatIntegration = new InterfaceProxy<IUCOfficeIntegration>();
        ConversationWindow openedChat = null;
        string[] participants = null;
        int conversations = 0;
        automation.Call = call =>
        {
            conversations++;
            participants = (string[])call.Args[1];
            Require((AutomationModalities)call.Args[0] == AutomationModalities.uiaConversationModeInstantMessage,
                "The Office provider starts the wrong conversation type.");
            Require(call.Args[2] == null && call.Args[3] == null, "Opening a chat includes an automatic message.");
            return openedChat;
        };
        chatIntegration.Call = call => call.MethodName == "GetAuthenticationInfo" ?
            (object)"" : automation.Instance;
        OfficePresence.OpenConversation(chatIntegration.Instance, new[] { alice, bob, alice });
        Require(participants.SequenceEqual(new[] { "sip:alice.sip@example.test", "sip:Bob@example.test" }),
            "The Office chat provider receives incorrect or duplicate identities.");
        // Handle a double-click before focus or pointer handling can consume the bubbling mouse event.
        var row = new OrgIndividual(alice, people => OfficePresence.OpenConversation(chatIntegration.Instance, people));
        Layout(row, 900, 30);
        var name = Descendants<TextBlock>(row).Single(text => text.Text == alice.DisplayName);
        foreach (var gesture in new[]
        {
            Tuple.Create(MouseButton.Left, 1), Tuple.Create(MouseButton.Right, 2), Tuple.Create(MouseButton.Left, 2)
        })
        {
            int before = conversations;
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, gesture.Item1)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent
            };
            typeof(MouseButtonEventArgs).GetProperty("ClickCount").SetValue(down, gesture.Item2);
            name.RaiseEvent(down);
            bool chat = gesture.Item1 == MouseButton.Left && gesture.Item2 == 2;
            Require(conversations == before + (chat ? 1 : 0) && down.Handled == chat,
                "Only a left-button double-click on a person's name should open and consume a chat gesture.");
            if (chat)
                Require(participants.SequenceEqual(new[] { alice.InstantMessageAddress }),
                    "Double-clicking a person opens a chat with the wrong recipient.");
        }
        var unavailable = new OrgIndividual(new UserStruct { DisplayName = "No Chat Address" },
            people => { throw new InvalidOperationException("A contact without an address opened a chat."); });
        var emptyDoubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Control.PreviewMouseDoubleClickEvent
        };
        unavailable.RaiseEvent(emptyDoubleClick);
        Require(!emptyDoubleClick.Handled, "A contact without a chat address consumes a messaging gesture.");

        // Double-click a person with an existing chat behind the chart or minimized.
        var chart = new Window { Content = row, Left = -3000, Top = -3000, Width = 300, Height = 80,
            ShowInTaskbar = false };
        var chatWindow = new Window { Left = -3000, Top = -3000, Width = 300, Height = 80,
            ShowInTaskbar = false, ShowActivated = false };
        try
        {
            chatWindow.Show();
            chart.Show();
            var chatHandle = new WindowInteropHelper(chatWindow).Handle;
            var chartHandle = new WindowInteropHelper(chart).Handle;
            var reported = new InterfaceProxy<ConversationWindow> { Call = call => chatHandle.ToInt64() };
            openedChat = reported.Instance;
            foreach (var state in new[] { WindowState.Normal, WindowState.Minimized })
            {
                chatWindow.WindowState = state;
                bool chartActive = chart.Activate() && GetForegroundWindow() == chartHandle;
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Control.PreviewMouseDoubleClickEvent });
                DrainPresenceEvents();
                Require(chatWindow.WindowState == WindowState.Normal, "Double-clicking leaves the chat minimized.");
                if (chartActive)
                {
                    Require(GetForegroundWindow() == chatHandle, $"The chat stayed behind the chart ({state}).");
                    Console.WriteLine("Chat foreground check passed ({0}).", state);
                }
                else Console.WriteLine("Skipped chat foreground check ({0}) because the chart was inactive.", state);
            }

            // The conversation has already opened when a provider declines to expose its window.
            reported.Call = call => { throw new NotImplementedException(); };
            int before = conversations;
            OfficePresence.OpenConversation(chatIntegration.Instance, new[] { alice });
            Require(conversations == before + 1, "A missing window handle opens the conversation twice.");
        }
        finally { chart.Close(); chatWindow.Close(); }

        string teamsUri = OfficePresence.CreateChatUri(new[] { alice, bob, alice }, "MsTeams");
        Require(teamsUri == "msteams://teams.microsoft.com/l/chat/0/0?users=Alice%40example.test,Bob%40example.test",
            "The Teams chat link loses or duplicates participants.");
        Require(OfficePresence.CreateChatUri(new[] { alice, bob }, "Lync") ==
            "im:<sip:alice.sip@example.test><sip:Bob@example.test>", "The Skype group chat uses the wrong identities.");
        bob.UserPrincipalName = "bob@example.test&message=unexpected";
        string escaped = OfficePresence.CreateChatUri(new[] { bob }, "MsTeams");
        Require(escaped == null || escaped.Contains("%26message%3D"),
            "A directory address can inject chat link parameters.");
        bob.UserPrincipalName = "bob@example.test,mallory@example.test";
        Require(OfficePresence.CreateChatUri(new[] { bob }, "MsTeams") ==
            "msteams://teams.microsoft.com/l/chat/0/0?users=Bob%40example.test",
            "An invalid directory identity does not fall back to its valid email address.");
        bob.Email = "";
        Require(OfficePresence.CreateChatUri(new[] { bob }, "MsTeams") == null,
            "A directory address can inject a chat participant.");
        Require(OfficePresence.CreateChatUri(new UserStruct[0], "MsTeams") == null,
            "An empty contact list opens a messaging client.");
    }
}
