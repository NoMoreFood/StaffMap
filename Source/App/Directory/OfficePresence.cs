using Microsoft.Office.Uc;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace StaffMap
{
    public sealed class OfficePresence : IDisposable
    {
        internal sealed class Provider
        {
            public string Name;
            public string DisplayName;
            public Guid ClassId;
            public string Problem;
            public bool IsSkype => ClassId == SkypeClassId ||
                string.Equals(Name, "Lync", StringComparison.OrdinalIgnoreCase);
        }

        private sealed class ContactEntry
        {
            public Contact Contact;
            public readonly List<UserStruct> Users = new List<UserStruct>();
            public _IContactEvents_OnContactInformationChangedEventHandler Changed;
            public DateTime? AwaySinceUtc;

            public void Detach()
            {
                try { if (Changed != null) Contact.OnContactInformationChanged -= Changed; }
                catch (Exception exception) { Trace.WriteLine(exception); }
            }
        }

        private readonly Dispatcher dispatcher;
        private readonly Func<Provider> discover;
        private readonly Func<Guid, UCOfficeIntegration> activate;
        private readonly Func<DateTime> utcNow;
        private readonly Dictionary<string, ContactEntry> contacts =
            new Dictionary<string, ContactEntry>(StringComparer.OrdinalIgnoreCase);
        private List<(UserStruct User, string Address)> users = new List<(UserStruct, string)>();
        private UCOfficeIntegration integration;
        private LyncClient client;
        private ContactManager manager;
        private ContactSubscription subscription;
        private _IUCOfficeIntegrationEvents_OnShuttingDownEventHandler shuttingDown;
        private _ILyncClientEvents_OnStateChangedEventHandler stateChanged;
        private Provider provider;
        private int generation;
        private int connectionGeneration;
        private DateTime lastPollUtc;
        private DateTime lastSubscriptionUtc;
        private bool needsContactLookup = true;
        private bool showAwayDuration;
        private bool disposed;
        private Action closeContactCard;
        private dynamic nameControl;

        private static readonly Guid SkypeClassId = typeof(UCOfficeIntegrationClass).GUID;
        private const string UnavailableDetails = "Sign in to Skype for Business, or sign in to Microsoft Teams " +
            "and register Teams as the chat app for Office. Click to reconnect.";

        public string Status { get; private set; } = "Presence Unavailable";
        public string StatusDetails { get; private set; } = UnavailableDetails;
        public event EventHandler StatusChanged;

        public OfficePresence(Dispatcher dispatcher) : this(dispatcher, DiscoverProvider, ActivateProvider)
        {
        }

        internal OfficePresence(Dispatcher dispatcher, Func<Provider> discover,
            Func<Guid, UCOfficeIntegration> activate, Func<DateTime> utcNow = null)
        {
            this.dispatcher = dispatcher;
            this.discover = discover;
            this.activate = activate;
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        private static int? FindSessionProcessId(string name)
        {
            using (var current = Process.GetCurrentProcess())
            {
                int session = current.SessionId;
                var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name));
                try { return processes.FirstOrDefault(process => process.SessionId == session)?.Id; }
                finally { foreach (var process in processes) process.Dispose(); }
            }
        }

        private static UCOfficeIntegration ActivateProvider(Guid id)
        {
            return (UCOfficeIntegration)Activator.CreateInstance(Type.GetTypeFromCLSID(id, true));
        }

        private static Provider DiscoverProvider() =>
            DiscoverProvider(@"Software\IM Providers", name => FindSessionProcessId(name).HasValue);

        internal static Provider DiscoverProvider(string providersKey, Func<string, bool> isRunning)
        {
            string name;
            using (var key = Registry.CurrentUser.OpenSubKey(providersKey))
                name = key?.GetValue("DefaultIMApp") as string;

            // A running Skype desktop client exposes the native SDK even without an Office provider registration.
            bool hasDefault = !string.IsNullOrWhiteSpace(name);
            if (!hasDefault) name = "Lync";
            bool skype = name.Equals("Lync", StringComparison.OrdinalIgnoreCase);
            bool running = skype && isRunning("lync.exe");
            if (!hasDefault && !running)
                return new Provider
                {
                    Problem = "No chat app is registered for Office. Start and sign in to Skype for Business, " +
                        "or register Teams as the chat app for Microsoft 365 and restart it."
                };

            bool teams = name.Equals("MsTeams", StringComparison.OrdinalIgnoreCase);
            Guid classId = skype ? SkypeClassId : teams ? new Guid("88435F68-FFC1-445F-8EDF-EF78B84BA1C7") : Guid.Empty;
            string processName = teams ? "ms-teams.exe" : null;
            string displayName = skype ? "Skype for Business" : teams ? "Microsoft Teams" : name;
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                {
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var registration = root.OpenSubKey(providersKey + "\\" + name))
                    {
                        if (registration == null) continue;
                        if (!skype) running |= registration.GetValue("UpAndRunning")?.ToString() == "2";
                        if (Guid.TryParse(registration.GetValue("GUID") as string, out var id) && id != Guid.Empty)
                            classId = id;
                        processName = registration.GetValue("ProcessName") as string ?? processName;
                        displayName = registration.GetValue("FriendlyName") as string ?? displayName;
                    }
                }
            }
            string problem = null;
            if (!running)
                problem = " is registered as the Office chat app but is not running. Start it and sign in.";
            else if (classId == Guid.Empty)
                problem = " reports that it is running, but its Office integration is not registered. " +
                    "Repair or reinstall it.";
            else if (!skype && !string.IsNullOrWhiteSpace(processName) && !isRunning(processName))
                problem = " reports that it is running, but its process " + processName + " was not found. Restart it.";
            return new Provider
            {
                Name = name, ClassId = classId, DisplayName = displayName,
                Problem = problem == null ? null : displayName + problem
            };
        }

        private static bool IsUnsupportedInterface(Exception error)
        {
            // COM uses these errors for an unsupported method, interface, or version argument.
            switch (unchecked((uint)error.HResult))
            {
                case 0x80004001: case 0x80004002: case 0x80020003: case 0x80070057: return true;
                default: return error is NotSupportedException;
            }
        }

        private static bool IsConnectionLost(Exception error)
        {
            // A disconnected COM object or RPC server cannot supply fresh presence through its cached handles.
            switch (unchecked((uint)error.HResult))
            {
                case 0x80010007: case 0x80010012: case 0x80010105: case 0x80010108: case 0x800401FD:
                case 0x800706BA: case 0x800706BE: case 0x800706BF: return true;
                default: return error is InvalidComObjectException;
            }
        }

        private static T GetOfficeInterface<T>(IUCOfficeIntegration source, OIInterface kind, bool skype)
            where T : class
        {
            const string current = "15.0.0.0", previous = "14.0.0.0";
            bool Advertises(string version)
            {
                try { return source.GetAuthenticationInfo(version) == "<authenticationinfo>"; }
                catch (Exception error) when (IsUnsupportedInterface(error) ||
                    error.HResult == unchecked((int)0x80004005))
                {
                    return false;
                }
            }

            // The Office marker is a version hint. Skype obtains the typed interface directly.
            bool previousFirst = !skype && !Advertises(current) && Advertises(previous);
            try
            {
                if (source.GetInterface(previousFirst ? previous : current, kind) is T result) return result;
            }
            catch (Exception error) when (IsUnsupportedInterface(error)) { Trace.WriteLine(error); }
            if (source.GetInterface(previousFirst ? current : previous, kind) is T fallback) return fallback;
            string feature = kind == OIInterface.oiInterfaceILyncClient ? "presence" : "messaging";
            throw new COMException("The provider returned no " + feature + " interface for Office 15 or 14.",
                unchecked((int)0x80004002));
        }

        private bool Connect(Provider current)
        {
            if (current != null && current.Problem == null && provider != null && current.ClassId == provider.ClassId &&
                string.Equals(current.Name, provider.Name, StringComparison.OrdinalIgnoreCase) &&
                client.State == ClientState.ucClientStateSignedIn) return true;
            Disconnect();
            if (current == null) return false;
            if (current.Problem != null)
            {
                SetStatus("Presence Unavailable", current.Problem + " Click to reconnect.");
                return false;
            }
            // Use Skype's built-in SDK class if its registered Office adapter lacks the client interface.
            void OpenClient(Guid classId)
            {
                integration = activate(classId);
                client = GetOfficeInterface<LyncClient>(integration,
                    OIInterface.oiInterfaceILyncClient, current.IsSkype);
            }
            try { OpenClient(current.ClassId); }
            catch (Exception error) when (current.IsSkype && current.ClassId != SkypeClassId &&
                (IsUnsupportedInterface(error) || error.HResult == unchecked((int)0x80040154)))
            {
                Trace.WriteLine(error);
                OpenClient(SkypeClassId);
            }
            if (client.State != ClientState.ucClientStateSignedIn)
            {
                Disconnect();
                SetStatus("Presence Unavailable", "Sign in to " + current.DisplayName + ". Click to reconnect.");
                return false;
            }
            var extended = current.IsSkype ? null : client as IClient2;
            try { manager = extended?.PrivateContactManager; }
            catch (Exception exception) when (exception is COMException || exception is NotImplementedException) { }
            manager = manager ?? client.ContactManager;
            provider = current;
            int session = connectionGeneration;
            shuttingDown = () => Post(() =>
            {
                if (session == connectionGeneration) Disconnect();
            });
            stateChanged = (sender, args) => Post(() =>
            {
                if (session != connectionGeneration) return;
                try
                {
                    // A queued notification can arrive after the client has already signed in again.
                    if (client.State != ClientState.ucClientStateSignedIn) Disconnect();
                    else lastSubscriptionUtc = default;
                }
                catch (Exception error) { ConnectionFailed(current, error); }
            });

            // Lifecycle events are optional; the refresh timer also detects sign-out and shutdown.
            try { integration.OnShuttingDown += shuttingDown; }
            catch (Exception exception) when (exception is COMException ||
                exception is InvalidCastException || exception is NotImplementedException)
            {
                Trace.WriteLine(exception);
                shuttingDown = null;
            }
            try { client.OnStateChanged += stateChanged; }
            catch (Exception exception) when (exception is COMException ||
                exception is InvalidCastException || exception is NotImplementedException)
            {
                Trace.WriteLine(exception);
                stateChanged = null;
            }
            SetStatus(current.DisplayName + " Presence", "Connected to " + current.DisplayName +
                ". Click to reconnect.");
            return true;
        }

        public async Task UpdateAsync(IEnumerable<UserStruct> members, bool includeAwayDuration = false)
        {
            if (disposed) return;
            Provider current = null;
            try
            {
                var requested = members.Select(user => (User: user, Address: user.InstantMessageAddress)).ToList();
                current = discover();
                DateTime now = utcNow();

                // After suspend or a long pause, sign-out and shutdown events may have been missed.
                if (provider != null && (now < lastPollUtc || now - lastPollUtc >= TimeSpan.FromMinutes(2)))
                    Disconnect();
                lastPollUtc = now;
                if (!Connect(current)) return;

                // Renew silent subscriptions even when the provider continues returning cached values.
                bool updateSubscription = showAwayDuration != includeAwayDuration ||
                    now - lastSubscriptionUtc >= TimeSpan.FromMinutes(5);
                showAwayDuration = includeAwayDuration;
                if (!users.SequenceEqual(requested))
                {
                    ClearUsers();
                    users = requested;
                }

                // Keep resolved contacts and their event handlers when retrying missing addresses.
                if (needsContactLookup)
                {
                    needsContactLookup = false;
                    int setupGeneration = generation, previousCount = contacts.Count, lookups = 0;
                    Exception lookupError = null;
                    foreach (var group in users.GroupBy(item => item.Address, item => item.User,
                        StringComparer.OrdinalIgnoreCase).Where(group => !string.IsNullOrWhiteSpace(group.Key)))
                    {
                        string address = group.Key;
                        if (contacts.ContainsKey(address)) continue;
                        if (++lookups % 25 == 0)
                        {
                            await Dispatcher.Yield(DispatcherPriority.Background);
                            if (disposed || generation != setupGeneration) return;
                        }
                        try
                        {
                            // Providers need not implement Contact.Uri, so the requested address is the identity.
                            var entry = new ContactEntry { Contact = manager.GetContactByUri(address) };
                            if (entry.Contact == null) continue;
                            entry.Users.AddRange(group);
                            contacts.Add(address, entry);
                            entry.Changed = (sender, args) => Post(() =>
                            {
                                if (generation == setupGeneration) RefreshContact(address, entry);
                            });

                            // Change events are optional because every pass also reads presence directly.
                            try { entry.Contact.OnContactInformationChanged += entry.Changed; }
                            catch (Exception exception)
                            {
                                Trace.WriteLine(exception);
                                entry.Changed = null;
                            }
                            if (subscription != null)
                            {
                                try { subscription.AddContact(entry.Contact); }
                                catch (Exception exception) when (!IsConnectionLost(exception))
                                {
                                    Trace.WriteLine(exception);
                                    ClearSubscription();
                                }
                            }
                        }
                        catch (Exception exception) when (!IsConnectionLost(exception))
                        {
                            Trace.WriteLine(exception);
                            if (lookupError == null) lookupError = exception;
                        }
                    }
                    needsContactLookup = contacts.Count - previousCount != lookups;
                    updateSubscription |= contacts.Count != previousCount;
                    if (contacts.Count == 0 && needsContactLookup)
                        throw lookupError ?? new InvalidOperationException(
                            provider.DisplayName + " could not resolve any of the map's SIP addresses.");
                }
                if (contacts.Count != 0 && (updateSubscription || subscription == null)) UpdateSubscription();

                // Read presence on every pass; providers need not raise contact events for other applications.
                int currentGeneration = generation, read = 0;
                foreach (var pair in contacts.ToArray())
                {
                    RefreshContact(pair.Key, pair.Value);
                    if (++read % 50 != 0) continue;
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (disposed || generation != currentGeneration) return;
                }
                lastPollUtc = utcNow();
            }
            catch (Exception exception) { ConnectionFailed(current, exception); }
        }

        private void ConnectionFailed(Provider current, Exception exception)
        {
            Trace.WriteLine(exception);
            Disconnect();
            string hint = IsConnectionLost(exception) ? " Staff Map will reconnect automatically." : "";
            switch (unchecked((uint)exception.HResult))
            {
                case 0x80040154: case 0x80080005: case 0x80070005:
                    hint = " Register it as the chat app for Office in its settings, restart it, and run both " +
                        "apps without administrator elevation.";
                    break;
                case 0x8002801D: case 0x80029C4A:
                    hint = " Its presence type library is not registered for this app. Repair the chat app or " +
                        "Microsoft 365, then restart both.";
                    break;
            }
            string identity = current == null ? "" : "\nRegistered Office provider: " + current.Name +
                " " + current.ClassId.ToString("B");
            SetStatus("Presence Unavailable", (current?.DisplayName ?? "The Office chat app") +
                " could not provide presence." + hint + "\n" + exception.Message + identity +
                "\nError: 0x" + exception.HResult.ToString("X8") + " (" +
                (Environment.Is64BitProcess ? "64" : "32") + "-bit app). Click to reconnect.");
        }

        private void UpdateSubscription()
        {
            // The provider can change the subscribed fields on the same contact list.
            try
            {
                if (subscription == null)
                {
                    subscription = manager.CreateSubscription();
                    foreach (var entry in contacts.Values) subscription.AddContact(entry.Contact);
                }
                var fields = new List<ContactInformationType>
                {
                    ContactInformationType.ucPresenceAvailability, ContactInformationType.ucPresenceActivity
                };
                bool skype = provider.IsSkype;
                if (skype) fields.Add(ContactInformationType.ucPresenceActivityId);
                if (showAwayDuration) fields.Add(ContactInformationType.ucPresenceIdleStartTime);
                void Subscribe()
                {
                    var types = fields.ToArray();
                    try { subscription.Subscribe(ContactSubscriptionRefreshRate.ucSubscriptionFreshnessHigh, types); }
                    catch (Exception error) when (!IsConnectionLost(error))
                    {
                        subscription.Subscribe(ContactSubscriptionRefreshRate.ucSubscriptionFreshnessLow, types);
                    }
                }
                try { Subscribe(); }
                catch (Exception error) when ((skype || showAwayDuration) && !IsConnectionLost(error))
                {
                    // Some providers accept only the basic presence fields.
                    fields.Remove(ContactInformationType.ucPresenceActivityId);
                    fields.Remove(ContactInformationType.ucPresenceIdleStartTime);
                    Subscribe();
                }
                lastSubscriptionUtc = utcNow();
            }
            catch (Exception exception) when (!IsConnectionLost(exception))
            {
                Trace.WriteLine(exception);
                ClearSubscription();
            }
        }

        private void ClearSubscription()
        {
            try { subscription?.Unsubscribe(); }
            catch (Exception exception) { Trace.WriteLine(exception); }
            subscription = null;
        }

        private static ContactAvailability ActivityAvailability(string activity)
        {
            switch (activity?.Trim().Replace(' ', '-').ToLowerInvariant())
            {
                case "available": case "online": return ContactAvailability.ucAvailabilityFree;
                case "inactive": case "idle": return ContactAvailability.ucAvailabilityFreeIdle;
                case "busy": case "in-a-meeting": case "in-a-conference": case "in-a-conference-call":
                case "in-a-call": case "on-the-phone": return ContactAvailability.ucAvailabilityBusy;
                case "do-not-disturb": case "presenting": case "urgent-interruptions-only":
                    return ContactAvailability.ucAvailabilityDoNotDisturb;
                case "be-right-back": return ContactAvailability.ucAvailabilityTemporarilyAway;
                case "away": case "off-work": return ContactAvailability.ucAvailabilityAway;
                case "offline": return ContactAvailability.ucAvailabilityOffline;
                default: return ContactAvailability.ucAvailabilityNone;
            }
        }

        private void RefreshContact(string address, ContactEntry entry)
        {
            // A queued event may refer to an object replaced for the same address.
            if (!contacts.TryGetValue(address, out var active) || active != entry) return;
            int availability = 0;
            string activity = "";
            bool receivedValue = false;
            Exception failure = null;
            object Read(ContactInformationType field)
            {
                try
                {
                    object value = entry.Contact.GetContactInformation(field);
                    receivedValue |= value != null && (!(value is string text) || !string.IsNullOrWhiteSpace(text));
                    return value;
                }
                catch (Exception error)
                {
                    Trace.WriteLine(error);
                    if (IsConnectionLost(error) || (failure == null && !IsUnsupportedInterface(error))) failure = error;
                    return null;
                }
            }

            // Skype can publish an activity token and a localized label without a numeric availability.
            try
            {
                availability = Convert.ToInt32(Read(ContactInformationType.ucPresenceAvailability));
                activity = Read(ContactInformationType.ucPresenceActivity) as string ?? "";
                if (availability == 0)
                {
                    var token = provider.IsSkype ? Read(ContactInformationType.ucPresenceActivityId) as string : null;
                    var fallback = ActivityAvailability(token);
                    if (fallback == ContactAvailability.ucAvailabilityNone) fallback = ActivityAvailability(activity);
                    availability = (int)fallback;
                }
            }
            catch (Exception exception) { Trace.WriteLine(exception); }

            // Keep the start of a continuous away observation when Teams omits its idle timestamp.
            string duration = null;
            if (UserStruct.IsAway(availability))
            {
                DateTime now = utcNow();
                if (!entry.AwaySinceUtc.HasValue || entry.AwaySinceUtc > now)
                    entry.AwaySinceUtc = now;
                if (showAwayDuration)
                {
                    DateTime? reported = ReadIdleStart(Read(ContactInformationType.ucPresenceIdleStartTime), now);
                    if (reported.HasValue) entry.AwaySinceUtc = reported;
                    TimeSpan elapsed = now - entry.AwaySinceUtc.Value;
                    duration = elapsed.Days > 0 ? $"{elapsed.Days}d {elapsed.Hours}h" :
                        elapsed.Hours > 0 ? $"{elapsed.Hours}h {elapsed.Minutes}m" :
                        elapsed.Minutes == 0 ? "<1 min" : $"{elapsed.Minutes} min";
                }
            }
            else entry.AwaySinceUtc = null;

            // Resolve a failed contact again on the next poll. Losing every contact requires a fresh client.
            if (failure != null && (!receivedValue || IsConnectionLost(failure)))
            {
                if (contacts.Count == 1)
                {
                    ConnectionFailed(provider, failure);
                    return;
                }
                contacts.Remove(address);
                needsContactLookup = true;
                entry.Detach();
                try { subscription?.RemoveContact(entry.Contact); }
                catch (Exception error)
                {
                    Trace.WriteLine(error);
                    ClearSubscription();
                }
                foreach (var user in entry.Users) user.SetPresence(0, "");
                return;
            }
            foreach (var user in entry.Users) user.SetPresence(availability, activity, duration);
        }

        private static DateTime? ReadIdleStart(object value, DateTime now)
        {
            try
            {
                // COM dates are UTC even when the interop marshaler leaves their kind unspecified.
                DateTime start;
                if (value is DateTime date)
                    start = date.Kind == DateTimeKind.Local ? date.ToUniversalTime() :
                        DateTime.SpecifyKind(date, DateTimeKind.Utc);
                else if (value is double serial) start = DateTime.FromOADate(serial);
                else if (value is string text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed)) start = parsed.UtcDateTime;
                else return null;
                return start > DateTime.FromOADate(0) && start <= now ? start : (DateTime?)null;
            }
            catch (ArgumentException exception)
            {
                Trace.WriteLine(exception);
                return null;
            }
        }

        private void ClearUsers()
        {
            generation++;
            needsContactLookup = true;
            ClearSubscription();
            foreach (var entry in contacts.Values) entry.Detach();
            foreach (var item in users) item.User.SetPresence(0, "");
            contacts.Clear();
            users.Clear();
        }

        public void Disconnect()
        {
            connectionGeneration++;
            ClearUsers();
            try
            {
                if (client != null && stateChanged != null) client.OnStateChanged -= stateChanged;
            }
            catch (Exception exception) { Trace.WriteLine(exception); }
            try
            {
                if (integration != null && shuttingDown != null) integration.OnShuttingDown -= shuttingDown;
            }
            catch (Exception exception) { Trace.WriteLine(exception); }
            client = null;
            manager = null;
            integration = null;
            shuttingDown = null;
            stateChanged = null;
            provider = null;
            SetStatus("Presence Unavailable");
        }

        private void Post(Action action)
        {
            if (!disposed && !dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(new Action(() => { if (!disposed) action(); }));
        }

        private void SetStatus(string status, string details = UnavailableDetails)
        {
            if (Status == status && StatusDetails == details) return;
            Status = status;
            StatusDetails = details;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            CloseContactCard();
            nameControl = null;
            Disconnect();
        }

        internal bool CloseContactCard()
        {
            var close = closeContactCard;
            if (close == null) return false;
            closeContactCard = null;
            try { close(); }
            catch (Exception exception) { Trace.WriteLine(exception); }
            return true;
        }

        internal bool TryShowContactCard(UserStruct user, Rect bounds)
        {
            CloseContactCard();
            string sip = user.InstantMessageAddress;
            if (disposed || user.IsVacant || sip.Length == 0) return false;
            string address = sip.Substring(4);
            int left = (int)Math.Round(bounds.Left), top = (int)Math.Round(bounds.Top);
            int right = (int)Math.Round(bounds.Right), bottom = (int)Math.Round(bounds.Bottom);

            // A signed-in classic Outlook session can display the full Office profile card.
            try
            {
                dynamic outlook = Marshal.GetActiveObject("Outlook.Application");
                dynamic session = outlook.Session;
                string mailbox = user.Email.Length > 0 ? user.Email : user.TeamsAddress;
                dynamic recipient = session.CreateRecipient(mailbox.Length > 0 ? mailbox : address);
                if (recipient.Resolve())
                {
                    const int msoContactCardFull = 1;
                    dynamic card = session.CreateContactCard(recipient.AddressEntry);
                    CoAllowSetForegroundWindow((object)card, IntPtr.Zero);
                    card.Show(msoContactCardFull, left, right, top, bottom, left, false);
                    closeContactCard = () => card.Close();
                    return true;
                }
            }
            catch (COMException exception) when ((uint)exception.HResult == 0x800401E3) { } // Outlook is closed.
            catch (Exception exception) { Trace.WriteLine(exception); }

            // Office's presence control can show the registered Teams or Skype persona without opening Outlook.
            try
            {
                if (nameControl == null)
                {
                    var type = Type.GetTypeFromProgID("Name.NameCtrl.1");
                    if (type == null) return false;
                    nameControl = Activator.CreateInstance(type);
                }
                if (nameControl.PresenceEnabled == 0) return false;
                const int mouseInput = 0;
                nameControl.ShowOOUI(address, mouseInput, left, bottom);
                closeContactCard = () => nameControl.HideOOUI();
                return true;
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                nameControl = null;
                return false;
            }
        }

        [DllImport("ole32.dll")]
        private static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object server,
            IntPtr reserved);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        public static string CreateChatUri(IEnumerable<UserStruct> members, string providerName)
        {
            bool skype = string.Equals(providerName, "Lync", StringComparison.OrdinalIgnoreCase);
            var addresses = members.Select(user => skype ? user.InstantMessageAddress : user.TeamsAddress)
                .Where(address => !string.IsNullOrWhiteSpace(address))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (addresses.Count == 0) return null;
            return skype ? "im:" + string.Concat(addresses.Select(address => "<" +
                Uri.EscapeDataString(address).Replace("%3A", ":").Replace("%40", "@") + ">")) :
                "msteams://teams.microsoft.com/l/chat/0/0?users=" +
                    string.Join(",", addresses.Select(Uri.EscapeDataString));
        }

        public static void StartConversation(IEnumerable<UserStruct> members)
        {
            try
            {
                var people = members.ToList();
                var current = DiscoverProvider();
                if (current.Problem == null)
                {
                    try
                    {
                        OpenConversation(ActivateProvider(current.ClassId), people, current.IsSkype);
                        return;
                    }
                    catch (Exception exception) { Trace.WriteLine(exception); }
                }
                string uri = CreateChatUri(people, current.Name);
                if (uri == null) return;

                // An existing client may handle the chat link in a different process from the shell launcher.
                try
                {
                    string clientName = uri.StartsWith("im:", StringComparison.Ordinal) ? "lync" : "ms-teams";
                    if (FindSessionProcessId(clientName) is int processId) AllowSetForegroundWindow(processId);
                }
                catch (Exception exception) { Trace.WriteLine(exception); }
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                MessageBox.Show("The messaging application could not be opened.", "Staff Map",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        internal static void OpenConversation(IUCOfficeIntegration integration, IEnumerable<UserStruct> members,
            bool skype = false)
        {
            var addresses = members.Select(user => user.InstantMessageAddress).Where(address => address.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (addresses.Length == 0) return;
            var automation = GetOfficeInterface<IAutomation>(integration, OIInterface.oiInterfaceIAutomation, skype);

            // Let the provider activate its own UI even when it does not expose a chat window handle.
            CoAllowSetForegroundWindow(automation, IntPtr.Zero);
            var chat = automation.StartConversation(AutomationModalities.uiaConversationModeInstantMessage,
                addresses, null, null);
            if (chat == null) return;

            // A tabbed conversation can return a child window. Activate its frame once the chat is open.
            try
            {
                const uint GA_ROOT = 2;
                const int SW_SHOW = 5, SW_RESTORE = 9;
                IntPtr window = GetAncestor(new IntPtr(chat.Handle), GA_ROOT);
                if (window == IntPtr.Zero) return;
                ShowWindowAsync(window, IsIconic(window) ? SW_RESTORE : SW_SHOW);
                SetForegroundWindow(window);
            }
            catch (Exception exception) { Trace.WriteLine(exception); }
        }
    }
}
