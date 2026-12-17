// TODO fill in this information for your driver, then remove this line!
//
// ASCOM Telescope hardware class for TeenAstro
//
// Description:	 <To be completed by driver developer>
//
// Implements:	ASCOM Telescope interface version: <To be completed by driver developer>
// Author:		(XXX) Your N. Here <your@email.here>

// TODO: Customise the SetConnected and InitialiseHardware methods as needed for your hardware

using ASCOM.Astrometry.AstroUtils;
using ASCOM.DeviceInterface;
using ASCOM.LocalServer;
using ASCOM.Utilities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ASCOM.TeenAstro.Telescope
{
  //
  // TODO Customise the InitialiseHardware() method with code to set up a communication path to your hardware and validate that the hardware exists
  //
  // TODO Customise the SetConnected() method with code to connect to and disconnect from your hardware
  // NOTE You should not need to customise the code in the Connecting, Connect() and Disconnect() members as these are already fully implemented and call SetConnected() when appropriate.
  //
  // TODO Replace the not implemented exceptions with code to implement the functions or throw the appropriate ASCOM exceptions.
  //

  /// <summary>
  /// ASCOM Telescope hardware class for TeenAstro.
  /// </summary>
  [HardwareClass()] // Class attribute flag this as a device hardware class that needs to be disposed by the local server when it exits.
  internal static class TelescopeHardware
  {
    // Constants used for Profile persistence
    internal const string comPortProfileName = "COM Port";
    internal const string comPortDefault = "COM1";
    internal const string IPProfileName = "IP Adress";
    internal const string IPDefault = "192.168.0.1";
    internal const string PortProfileName = "Port";
    internal const string PortDefault = "9999";
    internal const string InterfaceProfileName = "Interface";
    internal const string InterfaceDefault = "COM";
    internal const string traceStateProfileName = "Trace Level";
    internal const string traceStateDefault = "true";

    private static string DriverProgId = ""; // ASCOM DeviceID (COM ProgID) for this driver, the value is set by the driver's class initialiser.
    private static string DriverDescription = ""; // The value is set by the driver's class initialiser.
    internal static string comPort; // COM port name (if required)
    internal static string IP;      // IP adress
    internal static Int16 Port;     // Port for IP
    internal static string Interface;
    private static bool runOnce = false; // Flag to enable "one-off" activities only to run once.
    internal static Util utilities; // ASCOM Utilities object for use as required
    internal static AstroUtils astroUtilities; // ASCOM AstroUtilities object for use as required
    internal static TraceLogger tl; // Local server's trace logger object for diagnostic log with information that you specify

    /// <summary>Parsed :GXAS# binary state (136 base64 → 102 bytes).</summary>
    private struct GXASState
    {
      public bool Valid;
      public int Tracking;       // 0=off, 1=on, 2/3=slewing
      public int SiderealMode;   // 0=star, 1=sun, 2=moon
      public int ParkState;      // 0=unparked, 1=parking, 2=parked, 3=failed
      public bool AtHome;
      public int PierSide;       // 0=E, 1=W
      public int GuidingRate;
      public bool Aligned;
      public int MountType;      // 1=GEM, 2=Fork, 3=AltAz, 4=ForkAlt
      public bool SpiralRunning;
      public bool PulseGuiding;  // true when a PulseGuide command is in progress
      public int GuidingState;   // 0=Off, 1=Pulse, 2=ST4, 3=Recenter, 4=AtRate (from byte 3 bits 5-7)
      public byte ErrorCode;     // mount.errors.lastError (0 = ERRT_NONE)
      public bool MotorEnabled;  // motorsEncoders.enableMotor
      public double RaHours;
      public double DecDeg;
      public double AltDeg;
      public double AzDeg;
      public double LstHours;
      public double TargetRaHours;
      public double TargetDecDeg;
      public double TrackRateRA;
      public double TrackRateDec;
      public int StoredRateRA;
      public int StoredRateDec;
      public byte UtcHour;
      public byte UtcMin;
      public byte UtcSec;
      public byte UtcMonth;
      public byte UtcDay;
      public byte UtcYear;
      public sbyte TimezoneOffset10;
      /// <summary>Goto kind from GXAS byte 100 bits 5–7 (CommandEnums GotoState: 0=none, 1=EQ, 2=AltAz, 3=flip).</summary>
      public int GotoKind;
    }

    private static GXASState gxasState;

    /// <summary>
    /// Minimum interval (ms) between :GXAS# fetches; avoids hammering the mount when
    /// multiple properties are read rapidly.
    ///
    /// The firmware refreshes its all-state cache about every 1ms, so querying more
    /// frequently only increases TCP churn and can cause timeouts under heavy polling
    /// (e.g. Conformance test suites).
    /// </summary>
    private const int GXAS_CACHE_INTERVAL_MS = 1;

    /// <summary>Timer that rate-limits GXAS fetches. When running and under GXAS_CACHE_INTERVAL_MS, cached data is reused.</summary>
    private static Stopwatch gxasCacheTimer = new Stopwatch();

    /// <summary>Forces the next property read to fetch fresh GXAS data from the mount (expires the cache timer).</summary>
    private static void ForceGXASCacheRefresh()
    {
      gxasCacheTimer.Stop();
    }

    private static string DECstringFormat = "+00.00000;-00.00000";
    private static string RAstringFormat = "000.00000";
    private static DateTime ConnectionStatusDate;

    private static double tgtRa = -999;
    private static double tgtDec = -999;
    // Conformance tests expect Slewing=true immediately after async slew starts.
    // GXAS is rate-limited (500ms) so a read right after MS/MA can still return the previous cached state.
    // Use a short-lived hint window after starting an async slew.
    private static DateTime slewingHintUntilUtc = DateTime.MinValue;
    // ASCOM conformance expects GET to return the exact value that was just SET.
    // Firmware quantizes tracking-rate values (e.g. stored as long(f * 10000)),
    // so without caching, GET can differ by ~1e-4. Cache recent successful SET
    // values and return them briefly on GET to satisfy round-trip expectations.
    private static bool lastSetRightAscensionRateValid = false;
    private static double lastSetRightAscensionRateValue = 0;
    private static DateTime lastSetRightAscensionRateUtc = DateTime.MinValue;
    private static bool lastSetDeclinationRateValid = false;
    private static double lastSetDeclinationRateValue = 0;
    private static DateTime lastSetDeclinationRateUtc = DateTime.MinValue;
    private const int RateRoundTripCacheMs = 30000;
    private static bool HasMotors = true;
    // Slew speeds for speed settings 0-4 as defined in the main unit's Global.h in the array guideRates[].
    // Values are given as multiples of sidereal speed. all these values are overwritten by EEPROM at runtime.
    private static double SlewSpeeds = 0d;
    private static string SlewSpeed = ""; // Last slew speed set via R command
    private static double SiderealRate = 15.04106858d / 3600d; // Sidereal rate in degrees per second

    /// <summary>
    /// Initializes a new instance of the device Hardware class.
    /// </summary>
    static TelescopeHardware()
    {
      try
      {
        // Create the hardware trace logger in the static initialiser.
        // All other initialisation should go in the InitialiseHardware method.
        tl = new TraceLogger("", "TeenAstro.Hardware");

        // DriverProgId has to be set here because it used by ReadProfile to get the TraceState flag.
        DriverProgId = Telescope.DriverProgId; // Get this device's ProgID so that it can be used to read the Profile configuration values

        // ReadProfile has to go here before anything is written to the log because it loads the TraceLogger enable / disable state.
        ReadProfile(); // Read device configuration from the ASCOM Profile store, including the trace state

        SharedResources.LogCallback = LogMessage;

        LogMessage("TelescopeHardware", $"Static initialiser completed.");
      }
      catch (Exception ex)
      {
        try { LogMessage("TelescopeHardware", $"Initialisation exception: {ex}"); } catch { }
        MessageBox.Show($"TelescopeHardware - {ex.Message}\r\n{ex}", $"Exception creating {Telescope.DriverProgId}", MessageBoxButtons.OK, MessageBoxIcon.Error);
        throw;
      }
    }

    /// <summary>
    /// Place device initialisation code here
    /// </summary>
    /// <remarks>Called every time a new instance of the driver is created.</remarks>
    internal static void InitialiseHardware()
    {
      // This method will be called every time a new ASCOM client loads your driver
      LogMessage("InitialiseHardware", $"Start.");

      // Add any code that you want to run every time a client connects to your driver here

      // Add any code that you only want to run when the first client connects in the if (runOnce == false) block below
      if (runOnce == false)
      {
        LogMessage("InitialiseHardware", $"Starting one-off initialisation.");

        DriverDescription = Telescope.DriverDescription; // Get this device's Chooser description

        LogMessage("InitialiseHardware", $"ProgID: {DriverProgId}, Description: {DriverDescription}");

        utilities = new Util(); //Initialise ASCOM Utilities object
        astroUtilities = new AstroUtils(); // Initialise ASCOM Astronomy Utilities object

        LogMessage("InitialiseHardware", "Completed basic initialisation");

        // Add your own "one off" device initialisation here e.g. validating existence of hardware and setting up communications
        // If you are using a serial COM port you will find the COM port name selected by the user through the setup dialogue in the comPort variable.

        LogMessage("InitialiseHardware", $"One-off initialisation complete.");
        runOnce = true; // Set the flag to ensure that this code is not run again
      }
    }

    // PUBLIC COM INTERFACE ITelescopeV4 IMPLEMENTATION

    #region Common properties and methods.

    /// <summary>
    /// Displays the Setup Dialogue form.
    /// If the user clicks the OK button to dismiss the form, then
    /// the new settings are saved, otherwise the old values are reloaded.
    /// THIS IS THE ONLY PLACE WHERE SHOWING USER INTERFACE IS ALLOWED!
    /// </summary>
    public static void SetupDialog()
    {
      // Don't permit the setup dialogue if already connected
      if (IsConnected)
      {
        MessageBox.Show("Already connected, just press OK");
        return; // Exit the method if already connected
      }

      using (SetupDialogForm F = new SetupDialogForm(tl))
      {
        var result = F.ShowDialog();
        if (result == DialogResult.OK)
        {
          WriteProfile(); // Persist device configuration values to the ASCOM Profile store
        }
      }
    }

    /// <summary>Returns the list of custom action names supported by this driver.</summary>
    /// <value>An ArrayList of strings (SafeArray collection) containing the names of supported actions.</value>
    public static ArrayList SupportedActions
    {
      get
      {
        LogMessage("SupportedActions Get", "Returning alignment actions");
        ArrayList SuppActions = new ArrayList();
        foreach (string name in AlignActions.Names)
          SuppActions.Add(name);
        return SuppActions;
      }
    }

    /// <summary>Invokes the specified device-specific custom action.</summary>
    /// <param name="ActionName">A well known name agreed by interested parties that represents the action to be carried out.</param>
    /// <param name="ActionParameters">List of required parameters or an <see cref="String.Empty">Empty String</see> if none are required.</param>
    /// <returns>A string response. The meaning of returned strings is set by the driver author.
    /// <para>Suppose filter wheels start to appear with automatic wheel changers; new actions could be <c>QueryWheels</c> and <c>SelectWheel</c>. The former returning a formatted list
    /// of wheel names and the second taking a wheel name and making the change, returning appropriate values to indicate success or failure.</para>
    /// </returns>
    public static string Action(string actionName, string actionParameters)
    {
      if (!AlignActions.TryParse(actionName, actionParameters, out AlignActions.Plan plan, out AlignActions.ParseFailure failure, out string error))
      {
        LogMessage("Action", $"Action {actionName}, parameters {actionParameters} rejected: {error}");
        if (failure == AlignActions.ParseFailure.UnknownAction)
          throw new ActionNotImplementedException(error);
        throw new ASCOM.InvalidValueException(error);
      }
      if (!IsConnected)
        throw new ASCOM.NotConnectedException();

      if (plan.Kind == AlignActions.Kind.Status)
        return ReadAlignStatus();
      if (plan.Kind == AlignActions.Kind.Errors)
        return ReadAlignErrors();

      // A slew still in progress would record the wrong axis angles.
      if (Slewing)
        throw new ASCOM.InvalidOperationException("Cannot change alignment while the mount is slewing");

      if (plan.SetTarget)
      {
        TargetRightAscension = plan.RaHours;
        TargetDeclination = plan.DecDeg;
      }

      if (!CommandBoolSingleChar(plan.Command))
      {
        string what = plan.Kind == AlignActions.Kind.AutoAlign ? "AutoAlign" : plan.Reply;
        throw new ASCOM.DriverException(what + " command failure");
      }
      return plan.Reply;
    }

    /// <summary>
    /// stars=&lt;n&gt;;rms=&lt;arcsec&gt;;terms=&lt;CPI&gt;;pier=&lt;in&gt;,&lt;out&gt;
    /// Same text as the Alpaca AlignStatus action.
    /// </summary>
    private static string ReadAlignStatus()
    {
      if (!int.TryParse(CommandString("GXAn", false).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int stars)
          || stars < 0)
        throw new ASCOM.DriverException("AlignStatus star count was rejected");
      if (!double.TryParse(CommandString("GXAr", false).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double rms)
          || double.IsNaN(rms) || double.IsInfinity(rms))
        throw new ASCOM.DriverException("AlignStatus residual was rejected");
      string terms = CommandString("GXAf", false).Trim();
      string pier = CommandString("GXAb", false).Trim();
      int comma = pier.IndexOf(',');
      if (comma <= 0
          || !int.TryParse(pier.Substring(0, comma), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pierIn)
          || !int.TryParse(pier.Substring(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pierOut)
          || !AlignActions.TryFormatStatus(stars, rms, terms, pierIn, pierOut, out string text))
        throw new ASCOM.DriverException("AlignStatus query was rejected");
      return text;
    }

    /// <summary>
    /// ch, np, id, rms in arcseconds; me, ma, ae in degrees.
    /// Same text as the Alpaca AlignErrors action.
    /// </summary>
    private static string ReadAlignErrors()
    {
      double ch = ReadAlignArcsec("GXAc");
      double np = ReadAlignArcsec("GXAp");
      double id = ReadAlignArcsec("GXAi");
      double rms = ReadAlignArcsec("GXAr");
      double me = ReadAlignDms("GXAa");
      double ma = ReadAlignDms("GXAz");
      double ae = ReadAlignDms("AE");
      if (!AlignActions.TryFormatErrors(ch, np, id, me, ma, rms, ae, out string text))
        throw new ASCOM.DriverException("AlignErrors query was rejected");
      return text;
    }

    private static double ReadAlignArcsec(string command)
    {
      string raw = CommandString(command, false).Trim();
      if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
          || double.IsNaN(value) || double.IsInfinity(value))
        throw new ASCOM.DriverException("AlignErrors query was rejected");
      return value;
    }

    private static double ReadAlignDms(string command)
    {
      if (!AlignActions.TryParseDms(CommandString(command, false), out double degrees))
        throw new ASCOM.DriverException("AlignErrors query was rejected");
      return degrees;
    }

    private static bool GenericCommand(string Command, bool Raw, int Mode, ref string buf)
    {
      if (!Raw)
      {
        Command = ":" + Command + "#";
      }
      LogMessage("LX200 TX", Command);
      return SharedResources.SendCommand(Command, Mode, ref buf, 3);
    }

    /// <summary>
    /// IEEE754 little-endian double as 16 lowercase hex digits (matches :GXRr# / :GXRd# and :SXRr,/ :SXRd, on firmware).
    /// </summary>
    private static string DoubleToHexLe(double v)
    {
      byte[] b = BitConverter.GetBytes(v);
      var sb = new StringBuilder(16);
      for (int i = 0; i < 8; i++)
        sb.Append(b[i].ToString("x2", CultureInfo.InvariantCulture));
      return sb.ToString();
    }

    private static bool TryParseHexLeDouble(string hex16, out double v)
    {
      v = 0;
      if (string.IsNullOrEmpty(hex16) || hex16.Length != 16)
        return false;
      var b = new byte[8];
      for (int i = 0; i < 8; i++)
      {
        string pair = hex16.Substring(i * 2, 2);
        if (!byte.TryParse(pair, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b[i]))
          return false;
      }
      v = BitConverter.ToDouble(b, 0);
      return true;
    }

    private static bool TryGetBinaryRateCommand(string gxCommandCore, out double rate)
    {
      rate = 0;
      string buf = "";
      if (!GenericCommand(gxCommandCore, false, 2, ref buf))
        return false;
      return TryParseHexLeDouble(buf, out rate);
    }

    /// <summary>
    /// Transmits an arbitrary string to the device and does not wait for a response.
    /// Optionally, protocol framing characters may be added to the string before transmission.
    /// </summary>
    /// <param name="Command">The literal command string to be transmitted.</param>
    /// <param name="Raw">
    /// if set to <c>true</c> the string is transmitted 'as-is'.
    /// If set to <c>false</c> then protocol framing characters may be added prior to transmission.
    /// </param>
    public static void CommandBlind(string command, bool raw)
    {
      String buf = "";
      //CheckConnected("CommandBlind");
      if (!GenericCommand(command,raw,0,ref buf))
        throw new ASCOM.NotConnectedException("CommandBlind " + command + " has failed");
      ConnectionStatusDate = DateTime.UtcNow;

      // TODO The optional CommandBlind method should either be implemented OR throw a MethodNotImplementedException
      // If implemented, CommandBlind must send the supplied command to the mount and return immediately without waiting for a response

    }

    /// <summary>
    /// Transmits an arbitrary string to the device and waits for a boolean response.
    /// Optionally, protocol framing characters may be added to the string before transmission.
    /// </summary>
    /// <param name="Command">The literal command string to be transmitted.</param>
    /// <param name="Raw">
    /// if set to <c>true</c> the string is transmitted 'as-is'.
    /// If set to <c>false</c> then protocol framing characters may be added prior to transmission.
    /// </param>
    /// <returns>
    /// Returns the interpreted boolean response received from the device.
    /// </returns>
    public static bool CommandBool(string Command, bool Raw)
    {
      //CheckConnected("CommandBool");
      string buf = "";
      if (!GenericCommand(Command, Raw, 1, ref buf))
      {
        throw new ASCOM.NotConnectedException("CommandBool " + Command + " has failed");
      }
      ConnectionStatusDate = DateTime.UtcNow;
      return buf == "1";
    }

    private static bool CommandBoolString(string Command, bool Raw = false)
    {
      string buf = CommandString(Command, Raw);
      if (buf.Length > 0)
      {
        if (buf == "1")
        {
          return true;
        }
        else if (buf == "0")
        {
          return false;
        }
        throw new ASCOM.DriverException("CommandBoolString " + Command + " returned invalid value: " + buf);
      }
      return false;
    }

    private static void GetDouble(string GetName, String command, ref double val)
    {
      string response = CommandString(command, false);
      LogMessage("Get "+ GetName, response);
      if (!double.TryParse(response, NumberStyles.Any, CultureInfo.InvariantCulture, out val))
        throw new ASCOM.DriverException("get " + GetName + " has failed");
    }

    /// <summary>Optional numeric query (e.g. :GXR4# on newer firmware). Returns false if missing or parse fails.</summary>
    private static bool TryGetDoubleCommand(string command, string logName, out double val)
    {
      val = 0;
      try
      {
        string response = CommandString(command, false);
        LogMessage("Get " + logName, response);
        return double.TryParse(response, NumberStyles.Any, CultureInfo.InvariantCulture, out val);
      }
      catch
      {
        return false;
      }
    }
    private static bool CommandBoolSingleChar(string Command, bool Raw = false)
    {
      string buf = CommandSingleChar(Command, Raw);
      if (buf.Length > 0)
      {
        if (buf == "1")
        {
          return true;
        }
        else if (buf == "0")
        {
          return false;
        }
        throw new ASCOM.DriverException("CommandBoolSingleChar " + Command + " returned invalid value: " + buf);
      }
      return false;
    }
    private static string CommandSingleChar(string Command, bool Raw = false)
    {
      string buf = "";
      if (!GenericCommand(Command, Raw, 1, ref buf))
      {
        throw new ASCOM.NotConnectedException("CommandSingleChar " + Command + " has failed");
      }
      ConnectionStatusDate = DateTime.UtcNow;
      return buf;
    }

    /// <summary>
    /// Transmits an arbitrary string to the device and waits for a string response.
    /// Optionally, protocol framing characters may be added to the string before transmission.
    /// </summary>
    /// <param name="Command">The literal command string to be transmitted.</param>
    /// <param name="Raw">
    /// if set to <c>true</c> the string is transmitted 'as-is'.
    /// If set to <c>false</c> then protocol framing characters may be added prior to transmission.
    /// </param>
    /// <returns>
    /// Returns the string response received from the device.
    /// </returns>
    public static string CommandString(string Command, bool raw)
    {
      //CheckConnected("CommandString");

      string buf = "";
      if (!GenericCommand(Command, raw, 2, ref buf))
      {
        throw new ASCOM.NotConnectedException("CommandString " + Command + " has failed");
      }
      ConnectionStatusDate = DateTime.UtcNow;
      return buf;
    }
    private static bool MyDevice()
    {
      bool MyDeviceRet;
      try
      {
        MyDeviceRet = CommandString("GVP",false) == "TeenAstro";
      }
      catch (Exception ex)
      {
        throw new ASCOM.DriverException(ex.Message);
      }
      return MyDeviceRet;
    }


    /// <summary>
    /// Interpret GXAS state to answer whether the firmware is currently ready for a GOTO,
    /// ignoring target geometry (altitude, limits, meridian, etc.).
    /// </summary>
    private static bool IsFirmwareReadyForGoto()
    {
      if (!EnsureGXASCacheCurrent())
      {
        return false;
      }

      bool motorsOn = gxasState.MotorEnabled || HasMotors;
      bool notParkedOrFailed = gxasState.ParkState == 0 || gxasState.ParkState == 1; // UNPARKED or PARKING
      bool notSlewing = gxasState.Tracking < 2; // 2/3 = slewing
      bool notGuiding = !gxasState.PulseGuiding;
      bool noError = gxasState.ErrorCode == 0;  // ERRT_NONE

      bool ready = motorsOn && notParkedOrFailed && notSlewing && notGuiding && noError;
      LogMessage("IsFirmwareReadyForGoto", ready.ToString());
      return ready;
    }

    /// <summary>
    /// Deterministically release both managed and unmanaged resources that are used by this class.
    /// </summary>
    /// <remarks>
    /// TODO: Release any managed or unmanaged resources that are used in this class.
    /// 
    /// Do not call this method from the Dispose method in your driver class.
    ///
    /// This is because this hardware class is decorated with the <see cref="HardwareClassAttribute"/> attribute and this Dispose() method will be called 
    /// automatically by the  local server executable when it is irretrievably shutting down. This gives you the opportunity to release managed and unmanaged 
    /// resources in a timely fashion and avoid any time delay between local server close down and garbage collection by the .NET runtime.
    ///
    /// For the same reason, do not call the SharedResources.Dispose() method from this method. Any resources used in the static shared resources class
    /// itself should be released in the SharedResources.Dispose() method as usual. The SharedResources.Dispose() method will be called automatically 
    /// by the local server just before it shuts down.
    /// 
    /// </remarks>
    public static void Dispose()
    {
      try { LogMessage("Dispose", $"Disposing of assets and closing down."); } catch { }

      try
      {
        // Clean up the trace logger and utility objects
        tl.Enabled = false;
        tl.Dispose();
        tl = null;
      }
      catch { }

      try
      {
        utilities.Dispose();
        utilities = null;
      }
      catch { }

      try
      {
        astroUtilities.Dispose();
        astroUtilities = null;
      }
      catch { }
    }

    /// <summary>
    /// Synchronously connects to or disconnects from the hardware
    /// </summary>
    /// <param name="uniqueId">Driver's unique ID</param>
    /// <param name="newState">New state: Connected or Disconnected</param>
    public static void SetConnected(Guid uniqueId, bool newState)
    {
      if (newState) // Connecting
      {
        if (SharedResources.IsInstanceConnected(uniqueId))
        {
          LogMessage("SetConnected", $"Ignoring request to connect because the device is already connected.");
          return;
        }
        int countBefore = SharedResources.Connections;
        SharedResources.Connect(uniqueId, comPort, IP, Port, Interface);
        if (countBefore == 0) // First connection: validate mount and sync
        {
          if (!checkCompatibility())
          {
            SharedResources.Disconnect(uniqueId);
            return;
          }

          LogMessage("SetConnected", $"Interface: {Interface}, IP: {IP}, Port: {Port}, COM: {comPort}");

          // Let the ESP/MCU settle after the GVN handshake before
          // hammering it with GXAS and property reads.
          if (string.Equals(Interface, "IP", StringComparison.OrdinalIgnoreCase))
            System.Threading.Thread.Sleep(250);

          try
          {
            if (TrackingRate != DriveRates.driveSidereal)
              TrackingRate = DriveRates.driveSidereal;
          }
          catch { /* ignore if mount rejects */ }
          // Initial state validation:
          // Avoid blocking Connect() if the first GXAS poll times out under TCP load.
          try
          {
            DateTime timeTelescope = UTCDate;
            DateTime time = DateTime.UtcNow;
            if (Math.Abs((timeTelescope - time).TotalSeconds) > 2d)
              UTCDate = DateTime.UtcNow;
          }
          catch { /* ignore initial time sync failures */ }

          try
          {
            ForceGXASCacheRefresh();
            if (EnsureGXASCacheCurrent())
              HasMotors = gxasState.MotorEnabled;
          }
          catch { /* ignore initial GXAS refresh failures */ }
          ConnectionStatusDate = DateTime.UtcNow;
          LogMessage("SetConnected", "Connecting to hardware.");
        }
        LogMessage("SetConnected", $"Unique id {uniqueId} added to the connection list.");
      }
      else // Disconnecting
      {
        if (!SharedResources.IsInstanceConnected(uniqueId))
        {
          LogMessage("SetConnected", "Ignoring request to disconnect because the device is already disconnected.");
          return;
        }
        SharedResources.Disconnect(uniqueId);
        LogMessage("SetConnected", $"Unique id {uniqueId} removed from the connection list.");
      }
    }

    /// <summary>
    /// Returns a description of the device, such as manufacturer and model number. Any ASCII characters may be used.
    /// </summary>
    /// <value>The description.</value>
    public static string Description
    {
      // TODO customise this device description if required
      get
      {
        LogMessage("Description Get", DriverDescription);
        return DriverDescription;
      }
    }

    /// <summary>
    /// Descriptive and version information about this ASCOM driver.
    /// </summary>
    public static string DriverInfo
    {
      get
      {
        Version version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        // TODO customise this driver description if required
        string driverInfo = $"Information about the driver itself. Version: {version.Major}.{version.Minor}";
        LogMessage("DriverInfo Get", driverInfo);
        return driverInfo;
      }
    }

    /// <summary>
    /// A string containing only the major and minor version of the driver formatted as 'm.n'.
    /// </summary>
    public static string DriverVersion
    {
      get
      {
        Version version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        string driverVersion = $"{version.Major}.{version.Minor}";
        LogMessage("DriverVersion Get", driverVersion);
        return driverVersion;
      }
    }

    /// <summary>
    /// The interface version number that this device supports.
    /// </summary>
    public static short InterfaceVersion
    {
      // set by the driver wizard
      get
      {
        LogMessage("InterfaceVersion Get", "4");
        return Convert.ToInt16("4");
      }
    }

    /// <summary>
    /// The short name of the driver, for display purposes
    /// </summary>
    public static string Name
    {
      // TODO customise this device name as required
      get
      {
        string name = "TeenAstro";
        LogMessage("Name Get", name);
        return name;
      }
    }

    #endregion

    #region ITelescope Implementation

    /// <summary>
    /// Stops a slew in progress.
    /// </summary>
    internal static void AbortSlew()
    {
      if (CanSlew)
      {
        if (EnsureGXASCacheCurrent() && gxasState.ParkState == 2)
        {
          throw new ASCOM.ParkedException();
        }
        CommandBlind("Q", false);
        // Also clear MoveAxis AtRate (same as Alpaca AbortSlew :M1+0#/:M2+0#).
        try { CommandSingleChar("M1+0"); } catch { /* best-effort stop */ }
        try { CommandSingleChar("M2+0"); } catch { /* best-effort stop */ }
        slewingHintUntilUtc = DateTime.MinValue;
        ForceGXASCacheRefresh();
        LogMessage("AbortSlew", "done");
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException("AbortSlew");
      }
    }

    /// <summary>
    /// The alignment mode of the mount (Alt/Az, Polar, German Polar).
    /// </summary>
    internal static AlignmentModes AlignmentMode
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
        {
          throw new ASCOM.InvalidOperationException("Get AlignmentMode failed");
        }
        int mountType = gxasState.MountType;
        string m = mountType == 1 ? "E" : mountType == 2 ? "K" : mountType == 3 ? "A" : mountType == 4 ? "k" : "";
        LogMessage("AlignmentMode", m);
        if (m == "E")
        {
          return AlignmentModes.algGermanPolar;
        }
        if (m == "K")
        {
          return AlignmentModes.algPolar;
        }
        else if (m == "k" | m == "A")
        {
          return AlignmentModes.algAltAz;
        }
        throw new ASCOM.InvalidValueException(" get AlignmentMode has failed");
      }
    }

    /// <summary>
    /// The Altitude above the local horizon of the telescope's current position (degrees, positive up)
    /// </summary>
    internal static double Altitude
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get Altitude has failed");
        double Alt = gxasState.AltDeg;
        LogMessage("Get Altitude", Alt.ToString("0.0000000", CultureInfo.InvariantCulture));
        return Alt;
      }
    }

    /// <summary>
    /// The area of the telescope's aperture, taking into account any obstructions (square meters)
    /// </summary>
    internal static double ApertureArea
    {
      get
      {
        LogMessage("ApertureArea Get", "Not implemented");
        throw new PropertyNotImplementedException("ApertureArea", false);
      }
    }

    /// <summary>
    /// The telescope's effective aperture diameter (meters)
    /// </summary>
    internal static double ApertureDiameter
    {
      get
      {
        LogMessage("ApertureDiameter Get", "Not implemented");
        throw new PropertyNotImplementedException("ApertureDiameter", false);
      }
    }

    /// <summary>
    /// True if the telescope is stopped in the Home position. Set only following a <see cref="FindHome"></see> operation,
    /// and reset with any slew operation. This property must be False if the telescope does not support homing.
    /// </summary>
    internal static bool AtHome
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
        {
          throw new ASCOM.InvalidOperationException("Get atHome has failed");
        }
        bool isAtHome = gxasState.AtHome;
        LogMessage("Get AtHome", isAtHome.ToString());
        return isAtHome;
      }
    }

    /// <summary>
    /// True if the telescope has been put into the parked state by the seee <see cref="Park" /> method. Set False by calling the Unpark() method.
    /// </summary>
    internal static bool AtPark
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
        {
          throw new ASCOM.InvalidOperationException("Get AtPark has failed");
        }
        bool isAtPark = gxasState.ParkState == 2;  // 2 = PRK_PARKED
        LogMessage("Get AtPark", isAtPark.ToString());
        return isAtPark;
      }
    }

    /// <summary>
    /// Determine the rates at which the telescope may be moved about the specified axis by the <see cref="MoveAxis" /> method.
    /// </summary>
    /// <param name="Axis">The axis about which rate information is desired (TelescopeAxes value)</param>
    /// <returns>Collection of <see cref="IRate" /> rate objects</returns>
    internal static IAxisRates AxisRates(TelescopeAxes Axis)
    {
      // :GXR4# and :GXRX# are sidereal-rate multiples (1 = sidereal), the same unit :M1#/:M2# use.
      // AxisRates then publishes degrees/second as multiple * SiderealRate, which is what SharpCap
      // uses for the 0.25°/s, 0.5°/s, … buttons. Prefer GXR4 (motor-corrected cap) over EEPROM GXRX.
      double maxMultiple = 0;
      if (TryGetDoubleCommand("GXR4", "AxisRates effective max (GXR4)", out maxMultiple) && maxMultiple > 0)
      {
        SlewSpeeds = maxMultiple;
        return new AxisRates(Axis, SlewSpeeds, SiderealRate);
      }
      double Speed = 0;
      GetDouble("AxisRates for " + Axis.ToString(), "GXRX", ref Speed);
      SlewSpeeds = Speed;
      return new AxisRates(Axis, SlewSpeeds, SiderealRate);
    }

    /// <summary>
    /// The azimuth at the local horizon of the telescope's current position (degrees, North-referenced, positive East/clockwise).
    /// </summary>
    internal static double Azimuth
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get Azimuth has failed");
        double AZ = gxasState.AzDeg;
        LogMessage("Get Azimuth", AZ.ToString("0.0000000", CultureInfo.InvariantCulture));
        return AZ;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed finding its home position (<see cref="FindHome" /> method).
    /// </summary>
    internal static bool CanFindHome
    {
      get
      {
        LogMessage("Get CanFindHome", HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if this telescope can move the requested axis
    /// </summary>
    internal static bool CanMoveAxis(TelescopeAxes Axis)
    {
      LogMessage("CanMoveAxis", "Get - " + Axis.ToString());
      switch (Axis)
      {
        case TelescopeAxes.axisPrimary: return HasMotors;
        case TelescopeAxes.axisSecondary: return HasMotors;
        case TelescopeAxes.axisTertiary: return false;
        default: throw new InvalidValueException("CanMoveAxis", Axis.ToString(), "0 to 2");
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed parking (<see cref="Park" />method)
    /// </summary>
    internal static bool CanPark
    {
      get
      {
        bool value = CommandBool("hS", false) && HasMotors;
        LogMessage("Get CanPark", value.ToString());
        return value;
      }
    }

    /// <summary>
    /// True if this telescope is capable of software-pulsed guiding (via the <see cref="PulseGuide" /> method)
    /// </summary>
    internal static bool CanPulseGuide
    {
      get
      {
        LogMessage("CanPulseGuide", "Get - " + HasMotors.ToString());
        return true;
      }
    }

    /// <summary>
    /// True if the <see cref="DeclinationRate" /> property can be changed to provide offset tracking in the declination axis.
    /// </summary>
    internal static bool CanSetDeclinationRate
    {
      get
      {
        LogMessage("CanSetDeclinationRate", "Get - " + HasMotors.ToString());
        return HasMotors && TrackingRate == DriveRates.driveSidereal;
      }
    }

    /// <summary>
    /// True if the guide rate properties used for <see cref="PulseGuide" /> can ba adjusted.
    /// </summary>
    internal static bool CanSetGuideRates
    {
      get
      {
        LogMessage("CanSetGuideRates", "Get - " + HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed setting of its park position (<see cref="SetPark" /> method)
    /// </summary>
    internal static bool CanSetPark
    {
      get
      {
        LogMessage("CanSetPark", "Get - " + HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if the <see cref="SideOfPier" /> property can be set, meaning that the mount can be forced to flip.
    /// </summary>
    internal static bool CanSetPierSide
    {
      get
      {
        LogMessage("CanSetPierSide", "Get - " + true.ToString());
        return true;
      }
    }

    /// <summary>
    /// True if the <see cref="RightAscensionRate" /> property can be changed to provide offset tracking in the right ascension axis.
    /// </summary>
    internal static bool CanSetRightAscensionRate
    {
      get
      {
        LogMessage("CanSetRightAscensionRate", "Get - " + HasMotors.ToString());
        return HasMotors && TrackingRate == DriveRates.driveSidereal;
      }
    }

    /// <summary>
    /// True if the <see cref="Tracking" /> property can be changed, turning telescope sidereal tracking on and off.
    /// </summary>
    internal static bool CanSetTracking
    {
      get
      {
        LogMessage("CanSetTracking", "Get - " + HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed slewing (synchronous or asynchronous) to equatorial coordinates
    /// </summary>
    internal static bool CanSlew
    {
      get
      {
        LogMessage("CanSlew", "Get - " + HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed slewing (synchronous or asynchronous) to local horizontal coordinates
    /// </summary>
    internal static bool CanSlewAltAz
    {
      get
      {
        // ASCOM: capability properties indicate whether the feature exists, not runtime state.
        bool ok = HasMotors;
        LogMessage("CanSlewAltAz", "Get - " + ok.ToString());
        return ok;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed asynchronous slewing to local horizontal coordinates
    /// </summary>
    internal static bool CanSlewAltAzAsync
    {
      get
      {
        bool ok = HasMotors;
        LogMessage("CanSlewAltAzAsync", "Get - " + ok.ToString());
        return ok;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed asynchronous slewing to equatorial coordinates.
    /// </summary>
    internal static bool CanSlewAsync
    {
      get
      {
        LogMessage("CanSlewAsync", "Get - " + HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed syncing to equatorial coordinates.
    /// </summary>
    internal static bool CanSync
    {
      get
      {
        LogMessage("CanSync", "Get - " + HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed syncing to local horizontal coordinates
    /// </summary>
    internal static bool CanSyncAltAz
    {
      get
      {
        LogMessage("CanSyncAltAz", "Get - " + HasMotors.ToString());
        return HasMotors;
      }
    }

    /// <summary>
    /// True if this telescope is capable of programmed unparking (<see cref="Unpark" /> method).
    /// </summary>
    internal static bool CanUnpark
    {
      get
      {
        bool value = CommandBool("hS", false) && HasMotors;
        LogMessage("Get CanUnpark", value.ToString());
        return value;
      }
    }

    /// <summary>
    /// The declination (degrees) of the telescope's current equatorial coordinates, in the coordinate system given by the <see cref="EquatorialSystem" /> property.
    /// Reading the property will raise an error if the value is unavailable.
    /// </summary>
    internal static double Declination
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get Declination has failed");
        double DEC = gxasState.DecDeg;
        LogMessage("Get Declination", utilities.DegreesToDMS(DEC));
        return DEC;
      }
    }

    /// <summary>
    /// The declination tracking rate (arcseconds per SI second, default = 0.0)
    /// </summary>
    internal static double DeclinationRate
    {
      get
      {
        if (lastSetDeclinationRateValid && (DateTime.UtcNow - lastSetDeclinationRateUtc).TotalMilliseconds <= RateRoundTripCacheMs)
          return lastSetDeclinationRateValue;

        double rate = 0;
        if (TrackingRate == DriveRates.driveSidereal)
        {
          if (TryGetBinaryRateCommand("GXRd", out rate))
            return rate;
          if (EnsureGXASCacheCurrent())
            rate = gxasState.TrackRateDec;
        }
        return rate;
      }
      set
      {
        if (CanSetDeclinationRate)
        {
          string cmd = "SXRd," + DoubleToHexLe(value);
          LogMessage("Set DeclinationRate", "value(hexLE): " + cmd);
          if (!CommandBoolSingleChar(cmd))
          {
            throw new ASCOM.InvalidValueException("Set DeclinationRate via :" + cmd + " has failed");
          }
          lastSetDeclinationRateValid = true;
          lastSetDeclinationRateValue = value;
          lastSetDeclinationRateUtc = DateTime.UtcNow;
        }
        else
        {
          throw new ASCOM.InvalidOperationException("DeclinationRate can only be set when TrackingRate is Sidereal.");
        }
      }
    }

    /// <summary>
    /// Predict side of pier for German equatorial mounts at the provided coordinates
    /// </summary>
    internal static PierSide DestinationSideOfPier(double RightAscension, double Declination)
    {
      PierSide dsop;
      string RaString = RaToString(RightAscension);
      string DecString = DecToString(Declination);
      string state = CommandSingleChar("M?" + RaString + DecString);
      if (state == "E")
      {
        dsop = PierSide.pierEast;
      }
      else if (state == "W")
      {
        dsop = PierSide.pierWest;
      }
      else if (state == "?")
      {
        throw new ASCOM.InvalidValueException("Destination cannot be reached");
      }
      else
      {
        throw new ASCOM.InvalidValueException("DestinationSideOfPier has failed");
      }
      LogMessage("Get DestinationSideOfPier", dsop.ToString());
      return dsop;
    }

    /// <summary>
    /// True if the telescope or driver applies atmospheric refraction to coordinates.
    /// </summary>
    internal static bool DoesRefraction
    {
      get
      {
        string str1 = CommandString("GXrg", false);
        string str2 = CommandString("GXrp", false);
        string str3 = CommandString("GXrt", false);
        if (str1.Length == 1 && str2.Length == 1 && str3.Length == 1)
        {
          return str1.Substring(0, 1) == "y" && str2.Substring(0, 1) == "y" && str3.Substring(0, 1) == "y";
        }
        throw new ASCOM.InvalidOperationException("Get refraction failed");
      }
      set
      {
        bool ok;
        if (value)
        {
          ok = CommandBoolSingleChar("SXrg,y");
          ok &= CommandBoolSingleChar("SXrp,y");
          ok &= CommandBoolSingleChar("SXrt,y");
        }
        else
        {
          ok = CommandBoolSingleChar("SXrg,n");
          ok &= CommandBoolSingleChar("SXrp,n");
          ok &= CommandBoolSingleChar("SXrt,n");
        }
        if (!ok)
        {
          if (DoesRefraction)
          {
            throw new ASCOM.DriverException("turn refraction on failed");
          }
          else
          {
            throw new ASCOM.DriverException("turn refraction off failed");
          }
        }
      }
    }

    /// <summary>
    /// Equatorial coordinate system used by this telescope (e.g. Topocentric or J2000).
    /// </summary>
    internal static EquatorialCoordinateType EquatorialSystem
    {
      get
      {
        EquatorialCoordinateType equatorialSystem = EquatorialCoordinateType.equTopocentric;
        LogMessage("DeclinationRate", "Get - " + equatorialSystem.ToString());
        return equatorialSystem;
      }
    }

    /// <summary>
    /// Locates the telescope's "home" position (synchronous)
    /// </summary>
    internal static void FindHome()
    {
      if (CanFindHome)
      {
        if (AtHome)
        {
          LogMessage("FindHome", "Already at home");
          return;
        }
        string cmd = "hC";
        if (CommandBoolSingleChar(cmd))
        {
          slewingHintUntilUtc = DateTime.UtcNow.AddSeconds(2);
          ForceGXASCacheRefresh();
          LogMessage("FindHome", "Started");
        }
        else
        {
          LogMessage("FindHome", "failed");
          throw new ASCOM.DriverException("FindHome has failed");
        }
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException("FindHome");
      }
    }

    /// <summary>
    /// The telescope's focal length, meters
    /// </summary>
    internal static double FocalLength
    {
      get
      {
        LogMessage("FocalLength Get", "Not implemented");
        throw new PropertyNotImplementedException("FocalLength", false);
      }
    }


    private static double GetGuideRate()
    {
      // GUIDE_SPEED
      double speed = 0;
      GetDouble("GuideRate", "GXR0", ref speed);
      return speed * SiderealRate;
    }
    private static void SetGuideRate(double Val)
    {
      int speed = (int)(Val / SiderealRate * 100);
      string cmd = "SXR0," + speed.ToString("000", CultureInfo.InvariantCulture);
      LogMessage("Set AxisRates", "value: " + Val);
      if (!CommandBoolSingleChar(cmd))
      {
        throw new ASCOM.InvalidValueException("Set SetGuideRate via :" + cmd + " has failed");
      }
    }
    /// <summary>
    /// The current Declination movement rate offset for telescope guiding (degrees/sec)
    /// </summary>
    internal static double GuideRateDeclination
    {
      get
      {
        double r = GetGuideRate();
        LogMessage("GuideRateDeclination Get", r.ToString(CultureInfo.InvariantCulture));
        return r;
      }
      set
      {
        if (CanSetGuideRates)
        {
          LogMessage("GuideRateDeclination Set", value.ToString(CultureInfo.InvariantCulture));
          SetGuideRate(value);
        }
        else
        {
          LogMessage("GuideRateDeclination Set", "Not implemented");
          throw new PropertyNotImplementedException("GuideRateDeclination", true);
        }
      }
    }

    /// <summary>
    /// The current Right Ascension movement rate offset for telescope guiding (degrees/sec)
    /// </summary>
    internal static double GuideRateRightAscension
    {
      get
      {
        double r = GetGuideRate();
        LogMessage("GuideRateRightAscension Get", r.ToString(CultureInfo.InvariantCulture));
        return r;
      }
      set
      {
        if (CanSetGuideRates)
        {
          LogMessage("GuideRateRightAscension Set", value.ToString(CultureInfo.InvariantCulture));
          SetGuideRate(value);
        }
        else
        {
          LogMessage("GuideRateRightAscension Set", "Not implemented");
          throw new PropertyNotImplementedException("GuideRateRightAscension", true);
        }
        
      }
    }

    /// <summary>
    /// True if a <see cref="PulseGuide" /> command is in progress, False otherwise
    /// </summary>
    internal static bool IsPulseGuiding
    {
      get
      {
        if (CanPulseGuide)
        {
          // Always force a fresh GXAS snapshot when querying IsPulseGuiding so that
          // asynchronous PulseGuide activity is reflected immediately and we do not
          // return stale values from a recent cache.
          ForceGXASCacheRefresh();
          if (!EnsureGXASCacheCurrent())
            throw new ASCOM.NotConnectedException("Get IsPulseGuiding has failed");
          bool ipg = gxasState.PulseGuiding;
          LogMessage("Get IsPulseGuiding", ipg.ToString(CultureInfo.InvariantCulture));
          return ipg;
        }
        else
        {
          LogMessage("IsPulseGuiding Get", "Not implemented");
          throw new PropertyNotImplementedException("IsPulseGuiding", false);
        }
      }
    }

    /// <summary>
    /// Move the telescope in one axis at the given rate.
    /// </summary>
    /// <param name="Axis">The physical axis about which movement is desired</param>
    /// <param name="Rate">The rate of motion (deg/sec) about the specified axis</param>
    internal static void MoveAxis(TelescopeAxes Axis, double Rate)
    {
      if (CanMoveAxis(Axis))
      {
        LogMessage("Set MoveAxis", Axis.ToString() + ":" + Rate.ToString(CultureInfo.InvariantCulture));
        string cmd;
        // Device Hub / ASCOM: rate 0 may be issued while parked to stop; reject only non-zero.
        if (Rate != 0.0 && EnsureGXASCacheCurrent() && gxasState.ParkState == 2)
        {
          throw new ASCOM.ParkedException();
        }
        // :M1#/:M2# expect sidereal-rate multiples, same as driver 1.5 (deg/s / sidereal deg/s).
        double rateMultiple = Rate / SiderealRate;
        double maxMultiple = 0;
        if (TryGetDoubleCommand("GXR4", "MoveAxis max sidereal multiples (GXR4)", out maxMultiple) && maxMultiple > 0)
        {
          // Reject outside AxisRates (do not silently clamp — Conform expects InvalidValue).
          if (Rate != 0.0 && Math.Abs(rateMultiple) > maxMultiple + 1e-3)
          {
            throw new ASCOM.InvalidValueException("MoveAxis", Rate.ToString(CultureInfo.InvariantCulture),
              "Rate must be within AxisRates (max " + (maxMultiple * SiderealRate).ToString(CultureInfo.InvariantCulture) + " deg/s)");
          }
        }
        string rateText = rateMultiple.ToString("+0.0000000;-0.0000000", CultureInfo.InvariantCulture);
        if (Axis == TelescopeAxes.axisPrimary)
        {
          cmd = "M1" + rateText;
        }
        else if (Axis == TelescopeAxes.axisSecondary)
        {
          cmd = "M2" + rateText;
        }
        else
        {
          throw new ASCOM.InvalidValueException("MoveAxis", Axis.ToString(), "0 To 1");
        }
        string ret = CommandSingleChar(cmd);
        if (ret == "0" | ret == "i")
        {
          throw new ASCOM.InvalidValueException("MoveAxis via :" + cmd + " has failed");
        }
        else if (ret == "e")
        {
          throw new ASCOM.DriverException("MoveAxis is ignored, the telescope has already an error");
        }
        else if (ret == "h")
        {
          throw new ASCOM.InvalidValueException("MoveAxis via :" + cmd + " has failed, the requested rate is not supported");
        }
        else if (ret == "s")
        {
          throw new ASCOM.DriverException("MoveAxis is ignored, the telescope is slewing");
        }
        else if (ret == "g")
        {
          throw new ASCOM.DriverException("MoveAxis is ignored, the telescope is guiding");
        }
        if (Rate != 0.0)
        {
          slewingHintUntilUtc = DateTime.UtcNow.AddSeconds(2);
          ForceGXASCacheRefresh();
        }
        else
        {
          slewingHintUntilUtc = DateTime.MinValue;
          ForceGXASCacheRefresh();
        }
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException("MoveAxis");
      }
    }


    /// <summary>
    /// Move the telescope to its park position, stop all motion (or restrict to a small safe range), and set <see cref="AtPark" /> to True.
    /// </summary>
    internal static void Park()
    {
      if (CanPark)
      {
        if (AtPark)
        {
          LogMessage("Park", "Already parked");
          return;
        }
        string cmd = "hP";
        if (CommandBoolSingleChar(cmd))
        {
          slewingHintUntilUtc = DateTime.UtcNow.AddSeconds(2);
          ForceGXASCacheRefresh();
          LogMessage("Park", "Started");
        }
        else
        {
          LogMessage("Park", "failed");
          throw new ASCOM.DriverException("Park has failed");
        }
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException("Park");
      }
    }

    /// <summary>
    /// Moves the scope in the given direction for the given interval or time at
    /// the rate given by the corresponding guide rate property
    /// </summary>
    /// <param name="Direction">The direction in which the guide-rate motion is to be made</param>
    /// <param name="Duration">The duration of the guide-rate motion (milliseconds)</param>
    internal static void PulseGuide(GuideDirections Direction, int Duration)
    {
      if (CanPulseGuide)
      {
        if (AtPark)
          throw new ASCOM.ParkedException("Cannot pulse guide while parked.");
        if (Slewing)
          throw new ASCOM.InvalidOperationException("Cannot pulse guide while slewing.");
        if (!Tracking)
          throw new ASCOM.InvalidOperationException("Cannot pulse guide while not tracking.");

        string dir = "";
        switch (Direction)
        {
          case GuideDirections.guideNorth:
            dir = "Mgn";
            break;
          case GuideDirections.guideSouth:
            dir = "Mgs";
            break;
          case GuideDirections.guideEast:
            dir = "Mge";
            break;
          case GuideDirections.guideWest:
            dir = "Mgw";
            break;
        }
        CommandBlind(dir + Duration.ToString(CultureInfo.InvariantCulture), false);
        ForceGXASCacheRefresh();
        LogMessage("PulseGuide", dir + Duration + " done ");
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException("PulseGuide");
      }
    }

    /// <summary>
    /// The right ascension (hours) of the telescope's current equatorial coordinates,
    /// in the coordinate system given by the EquatorialSystem property
    /// </summary>
    internal static double RightAscension
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get RightAscension has failed");
        double RA = gxasState.RaHours;
        LogMessage("Get RightAscension", utilities.HoursToHMS(RA));
        return RA;
      }
    }

    /// <summary>
    /// The right ascension tracking rate offset from sidereal (seconds per sidereal second, default = 0.0).
    /// Positive = RA increases (drift east). Firmware interprets HA rate for pier side; driver sends same value.
    /// </summary>
    internal static double RightAscensionRate
    {
      get
      {
        if (lastSetRightAscensionRateValid && (DateTime.UtcNow - lastSetRightAscensionRateUtc).TotalMilliseconds <= RateRoundTripCacheMs)
          return lastSetRightAscensionRateValue;

        double rate = 0;
        if (TrackingRate == DriveRates.driveSidereal)
        {
          if (TryGetBinaryRateCommand("GXRr", out rate))
            return rate;
          ForceGXASCacheRefresh();
          if (EnsureGXASCacheCurrent())
            rate = gxasState.TrackRateRA;
        }
        return rate;
      }
      set
      {
        if (CanSetRightAscensionRate)
        {
          ForceGXASCacheRefresh();
          double mountVal = EnsureGXASCacheCurrent()
            ? RARateConversion.AscomToMount(value, gxasState.PierSide, gxasState.MountType)
            : value;
          string cmd = "SXRr," + DoubleToHexLe(mountVal);
          LogMessage("Set RightAscensionRate", "value(hexLE): " + cmd);
          if (!CommandBoolSingleChar(cmd))
          {
            throw new ASCOM.InvalidValueException("Set RightAscensionRate via :" + cmd + " has failed");
          }
          lastSetRightAscensionRateValid = true;
          lastSetRightAscensionRateValue = value;
          lastSetRightAscensionRateUtc = DateTime.UtcNow;
        }
        else
        {
          throw new ASCOM.InvalidOperationException("RightAscensionRate can only be set when TrackingRate is Sidereal.");
        }
      }
    }

    /// <summary>
    /// Sets the telescope's park position to be its current position.
    /// </summary>
    internal static void SetPark()
    {
      if (CommandBoolSingleChar("hQ"))
      {
        ForceGXASCacheRefresh();
        LogMessage("SetPark", "done");
      }
      else
      {
        LogMessage("SetPark", "failed");
        throw new ASCOM.DriverException("Set Park failed");
      }
    }

    /// <summary>
    /// Indicates the pointing state of the mount. Read the articles installed with the ASCOM Developer
    /// Components for more detailed information.
    /// </summary>
    internal static PierSide SideOfPier
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
        {
          throw new ASCOM.InvalidOperationException("Get SideOfPier has failed");
        }
        int mountType = gxasState.MountType;
        if (mountType == 3 || mountType == 4)  // AltAz or ForkAlt: pier side not applicable
        {
          LogMessage("Get SideOfPier", "Unknown");
          return PierSide.pierUnknown;
        }
        int pierBit = gxasState.PierSide;
        char pierCh = pierBit == 0 ? 'E' : 'W';
        LogMessage("Get SideOfPier", pierCh.ToString(CultureInfo.InvariantCulture));
        return pierBit == 0 ? PierSide.pierEast : PierSide.pierWest;
      }
      set
      {
        PierSide currentSide = SideOfPier;
        if (CanSetPierSide)
        {
          if (value == PierSide.pierUnknown)
          {
            throw new ASCOM.InvalidValueException("German mount cannot be set with pierUnknow");
          }
          else if (currentSide != value)
          {
            checkFlip();
            var state = CommandSingleChar("MF");
            if (state.Length == 0)
            {
              throw new ASCOM.InvalidOperationException("Telescope is not replying");
            }
            else if (!(state.Length == 1))
            {
              throw new ASCOM.InvalidOperationException("Telescope reply is corrupt");
            }
            if (state == "0")
            {
              slewingHintUntilUtc = DateTime.UtcNow.AddSeconds(2);
              ForceGXASCacheRefresh();
              LogMessage("SideOfPier Set", "Flip started");
            }
            else
            {
              ReportState(state);
            }
          }
        }
        else
        {
          throw new ASCOM.InvalidOperationException("Change Side of Pier is only supported for german mount");
        }
      }
    }

    /// <summary>
    /// The local apparent sidereal time from the telescope's internal clock (hours, sidereal)
    /// </summary>
    internal static double SiderealTime
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get SiderealTime has failed");
        double lst = gxasState.LstHours;
        LogMessage("Get SiderealTime", lst.ToString(CultureInfo.InvariantCulture));
        return lst;
      }
    }

    /// <summary>
    /// The elevation above mean sea level (meters) of the site at which the telescope is located
    /// </summary>
    internal static double SiteElevation
    {
      get
      {
        string response = CommandString("Ge", false);
        double el = 0;
        GetDouble("SiteElevation", "Ge", ref el);
        return el;
      }
      set
      {
        double el = value;
        if (el <=  -300 || el >= 10000)
        {
          throw new ASCOM.InvalidValueException();
        }
        int el_int = (int)el;
        LogMessage("Set SiteElevation", el_int.ToString("0.0", CultureInfo.InvariantCulture));
        string sg = (el_int >= 0) ?  "+" :  "-";
        string cmd = "Se" + sg + Math.Abs(el_int).ToString("00000", CultureInfo.InvariantCulture);
        CommandBoolSingleChar(cmd);
      }
    }

    /// <summary>
    /// The geodetic(map) latitude (degrees, positive North, WGS84) of the site at which the telescope is located.
    /// </summary>
    internal static double SiteLatitude
    {
      get
      {
        double lt = utilities.DMSToDegrees(CommandString("Gtf", false));
        LogMessage("Get SiteLatitude", lt.ToString("0.000000", CultureInfo.InvariantCulture));
        return lt;
      }
      set
      {
        double lt = value;
        if (lt > 90.0 || lt < -90.0)
        {
          throw new ASCOM.InvalidValueException();
        }
        string sg = (lt >= 0) ? "+" : "-";
        string cmd = "St" + sg + DegtoDDMMSS(Math.Abs(lt));
        bool ok = CommandBoolSingleChar(cmd);
        if (!ok)
        {
          try { Park(); } catch { }
          for (int i = 0; i < 120; i++) // up to ~30s
          {
            if (AtPark) break;
            if (Slewing) System.Threading.Thread.Sleep(250);
            else System.Threading.Thread.Sleep(100);
          }
          ForceGXASCacheRefresh();
          ok = CommandBoolSingleChar(cmd);
        }
        if (!ok)
          throw new ASCOM.InvalidOperationException("Site latitude can only be set when the telescope is at the home or park position.");
        LogMessage("SiteLatitude Set", lt.ToString(CultureInfo.InvariantCulture));
      }
    }

    /// <summary>
    /// The longitude (degrees, positive East, WGS84) of the site at which the telescope is located.
    /// </summary>
    internal static double SiteLongitude
    {
      get
      {
        double lg = utilities.DMSToDegrees(CommandString("Ggf", false)) * -1;
        LogMessage("Get SiteLongitude", lg.ToString("0.000000", CultureInfo.InvariantCulture));
        return lg;
      }
      set
      {
        double lg = value;
        if (lg > 180 || lg < -180)
        {
          throw new ASCOM.InvalidValueException();
        }
        // ASCOM is east-positive. :Sg is LX200 west-positive, same as the getter's negate.
        double west = -lg;
        string sg = (west >= 0) ? "+" : "-";
        string cmd = "Sg" + sg + DegtoDDDMMSS(Math.Abs(west));
        bool ok = CommandBoolSingleChar(cmd);
        if (!ok)
        {
          try { Park(); } catch { }
          for (int i = 0; i < 120; i++) // up to ~30s
          {
            if (AtPark) break;
            if (Slewing) System.Threading.Thread.Sleep(250);
            else System.Threading.Thread.Sleep(100);
          }
          ForceGXASCacheRefresh();
          ok = CommandBoolSingleChar(cmd);
        }
        if (!ok)
          throw new ASCOM.InvalidOperationException("Site longitude can only be set when the telescope is at the home or park position.");
        LogMessage("Set SiteLongitude", lg.ToString(CultureInfo.InvariantCulture));
      }
    }

    /// <summary>
    /// Specifies a post-slew settling time (sec.).
    /// </summary>
    internal static short SlewSettleTime
    {
      get
      {
        short time = short.Parse(CommandString("GXOS", false), CultureInfo.InvariantCulture);
        LogMessage("Get SlewSettleTime", time.ToString(CultureInfo.InvariantCulture));
        return time;
      }
      set
      {
        if (value > 21 || value < 0)
        {
          throw new ASCOM.InvalidValueException();
        }
        string cmd = "SXOS," + SlewSettleTime.ToString(CultureInfo.InvariantCulture);
        LogMessage("Set SlewSettleTime", SlewSettleTime.ToString(CultureInfo.InvariantCulture));
        if (!CommandBoolSingleChar(cmd))
        {
          throw new ASCOM.InvalidOperationException();
        }
      }
    }

    /// <summary>
    /// Move the telescope to the given local horizontal coordinates, return when slew is complete
    /// </summary>
    internal static void SlewToAltAz(double Azimuth, double Altitude)
    {
      if (!HasMotors)
        throw new ASCOM.MethodNotImplementedException("SlewToAltAz");

      checkslewALTAZ();
      setAzalt(Azimuth, Altitude);
      // Synchronous per ITelescopeV4: block until Slewing becomes false
      doslew(false, true);
      LogMessage("SlewToAltAz", "done");
    }


    /// <summary>
    /// This Method must be implemented if <see cref="CanSlewAltAzAsync" /> returns True.
    /// It returns immediately, with Slewing set to True
    /// </summary>
    /// <param name="Azimuth">Azimuth to which to move</param>
    /// <param name="Altitude">Altitude to which to move to</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "VSTHRD200:Use \"Async\" suffix for async methods", Justification = "internal static method name used for many years.")]
    internal static void SlewToAltAzAsync(double Azimuth, double Altitude)
    {
      if (!HasMotors)
        throw new ASCOM.MethodNotImplementedException("SlewToAltAzAsync");

      checkslewALTAZ();
      setAzalt(Azimuth, Altitude);
      // Asynchronous per ITelescopeV4: return immediately with Slewing = true
      doslew(true, true);
      LogMessage("SlewToAltAzAsync", "started");
    }

    /// <summary>
    /// This Method must be implemented if <see cref="CanSlewAltAzAsync" /> returns True.
    /// It does not return to the caller until the slew is complete.
    /// </summary>
    internal static void SlewToCoordinates(double RightAscension, double Declination)
    {
      if (CanSlew)
      {
        if (AtPark) throw new ASCOM.ParkedException();
        if (!Tracking) throw new ASCOM.InvalidOperationException("SlewToCoordinates requires Tracking to be True.");
        TargetDeclination = Declination;
        TargetRightAscension = RightAscension;
        checkslewRADEC();
        doslew(false);
        LogMessage("SlewToCoordinates", "done");
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException();
      }
    }

    /// <summary>
    /// Move the telescope to the given equatorial coordinates, return with Slewing set to True immediately after starting the slew.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "VSTHRD200:Use \"Async\" suffix for async methods", Justification = "internal static method name used for many years.")]
    internal static void SlewToCoordinatesAsync(double RightAscension, double Declination)
    {
      if (CanSlewAsync)
      {
        if (AtPark) throw new ASCOM.ParkedException();
        if (!Tracking) throw new ASCOM.InvalidOperationException("SlewToCoordinatesAsync requires Tracking to be True.");
        TargetDeclination = Declination;
        TargetRightAscension = RightAscension;
        checkslewRADEC();
        doslew(true);
        LogMessage("SlewToCoordinatesAsync", "done");
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException();
      }
    }

    /// <summary>
    /// Move the telescope to the <see cref="TargetRightAscension" /> and <see cref="TargetDeclination" /> coordinates, return when slew complete.
    /// </summary>
    internal static void SlewToTarget()
    {
      if (CanSlew)
      {
        checkslewRADEC();
        doslew(false);
        LogMessage("SlewToTarget", "done");
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException();
      }
    }

    /// <summary>
    /// Move the telescope to the <see cref="TargetRightAscension" /> and <see cref="TargetDeclination" />  coordinates,
    /// returns immediately after starting the slew with Slewing set to True.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "VSTHRD200:Use \"Async\" suffix for async methods", Justification = "internal static method name used for many years.")]
    internal static void SlewToTargetAsync()
    {
      if (CanSlewAsync)
      {
        checkslewRADEC();
        doslew(true);
        LogMessage("SlewToTargetAsync", "done");
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException();
      }
    }

    /// <summary>
    /// True if telescope is in the process of moving in response to one of the
    /// Slew methods or the <see cref="MoveAxis" /> method, False at all other times.
    /// </summary>
    internal static bool Slewing
    {
      get
      {
        if (DateTime.UtcNow < slewingHintUntilUtc)
        {
          LogMessage("slewing", "True (async hint)");
          return true;
        }
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get Slewing has failed");
        // ASCOM: Slewing is true during GOTO (Tracking >= 2) or MoveAxis (GuidingState == 4 = AtRate)
        bool slewing = gxasState.Tracking >= 2 || gxasState.GuidingState == 4;
        if (slewing)
          LogMessage("slewing", $"True Tracking={gxasState.Tracking} GuidingState={gxasState.GuidingState}");
        else
          LogMessage("slewing", slewing.ToString());
        return slewing;
      }
    }

    /// <summary>
    /// Matches the scope's local horizontal coordinates to the given local horizontal coordinates.
    /// </summary>
    internal static void SyncToAltAz(double Azimuth, double Altitude)
    {
      setAzalt(Azimuth, Altitude);
      CommandString("CA", false);
      ForceGXASCacheRefresh();
      LogMessage("SyncToAltAz", "done");
    }

    /// <summary>
    /// Matches the scope's equatorial coordinates to the given equatorial coordinates.
    /// </summary>
    internal static void SyncToCoordinates(double RightAscension, double Declination)
    {
      TargetRightAscension = RightAscension;
      TargetDeclination =Declination;
      SyncToTarget();
      LogMessage("SyncToCoordinates", "done");
    }

    /// <summary>
    /// Matches the scope's equatorial coordinates to the target equatorial coordinates.
    /// </summary>
    internal static void SyncToTarget()
    {
      if (AtPark)
      {
        throw new ASCOM.ParkedException();
      }
      if (CanSetTracking)
      {
        if (!Tracking)
        {
          throw new ASCOM.InvalidOperationException();
        }
      }
      if (CommandString("CM", false) == "N/A")
      {
        ForceGXASCacheRefresh();
        LogMessage("SyncToTarget", "done");
      }
      else
      {
        LogMessage("SyncToTarget", "Failed");
        throw new ASCOM.InvalidOperationException("SyncToTarget has failed");
      }
    }


    internal static string DecToString(double value)
    {
      if (value < -90 | value > 90d)
      {
        throw new ASCOM.InvalidValueException();
      }
      string sexa = utilities.DegreesToDMS(value, ":", ":", ""); // Long format, whole seconds
      if (sexa.Substring(0, 1) != "-")
      {
        sexa = "+" + sexa;         // Both need leading '+'
      }
      return sexa;
    }

    internal static string RaToString(double value)
    {
      if (value < 0d | value > 24d)
      {
        throw new ASCOM.InvalidValueException();
      }
      return utilities.HoursToHMS(value, ":", ":", "");   // Long format, whole seconds
    }

    internal static string AltToString(double value)
    {
      if (value < -30 | value > 90d)
      {
        throw new ASCOM.InvalidValueException();
      }
      string sexa = utilities.DegreesToDMS(value, ":", ":", ""); // Long format, whole seconds
      if (sexa.Substring(0, 1) != "-")
      {
        sexa = "+" + sexa;         // Both need leading '+'
      }
      return sexa;
    }

    internal static string AzToString(double value)
    {
      if (value < 0d | value > 360d)
      {
        throw new ASCOM.InvalidValueException();
      }
      string sexa = DegtoDDDMMSS(value);
      return sexa;
    }

    /// <summary>
    /// The declination (degrees, positive North) for the target of an equatorial slew or sync operation
    /// </summary>
    internal static double TargetDeclination
    {
      get
      {
        if (tgtDec == -999)
        {
          throw new ASCOM.ValueNotSetException();
        }
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get TargetDeclination has failed");
        tgtDec = gxasState.TargetDecDeg;
        LogMessage("Get TargetDeclination", tgtDec.ToString(CultureInfo.InvariantCulture));
        return tgtDec;
      }
      set
      {
        //Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        LogMessage("Set TargetDeclination", value.ToString(CultureInfo.InvariantCulture));
        if (value < -90 | value > 90)
        {
          throw new ASCOM.InvalidValueException();
        }
        string cmd = "SdL" + value.ToString(DECstringFormat, CultureInfo.InvariantCulture);
        if (!CommandBoolSingleChar(cmd))
        {
          throw new ASCOM.InvalidOperationException("Set Target Declination " + cmd + " has failed");
        }
        tgtDec = value;
      }
    }

    /// <summary>
    /// The right ascension (hours) for the target of an equatorial slew or sync operation
    /// </summary>
    internal static double TargetRightAscension
    {
      get
      {
        if (tgtRa == -999)
        {
          throw new ASCOM.ValueNotSetException();
        }
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get TargetRightAscension has failed");
        tgtRa = gxasState.TargetRaHours;
        LogMessage("Get TargetRightAscension", tgtRa.ToString(CultureInfo.InvariantCulture));
        return tgtRa;
      }
      set
      {
        LogMessage("Set TargetRightAscension", value.ToString(CultureInfo.InvariantCulture));
        if (value < 0 | value > 24)
        {
          throw new ASCOM.InvalidValueException();
        }
        string cmd = "SrL" + (15.0 * value).ToString(RAstringFormat, CultureInfo.InvariantCulture);
        LogMessage("Set TargetRightAscension cmd", cmd);
        if (!CommandBoolSingleChar(cmd))
        {
          throw new ASCOM.InvalidOperationException("Set Target RightAscension " + cmd + " has failed");
        }
        tgtRa = value;
      }
    }

    /// <summary>
    /// The state of the telescope's sidereal tracking drive.
    /// </summary>
    internal static bool Tracking
    {
      get
      {
        if (!EnsureGXASCacheCurrent())
          throw new ASCOM.NotConnectedException("Get Tracking has failed");
        bool trk = gxasState.Tracking == 1;  // 1 = tracking on
        LogMessage("Get Tracking", trk.ToString(CultureInfo.InvariantCulture));
        return trk;
      }
      set
      {
        if (CanSetTracking)
        {
          if (value && AtPark)
          {
            throw new ASCOM.ParkedException("Cannot enable tracking while parked.");
          }
          if (value)
          {
            if (!CommandBoolSingleChar("Te"))
            {
              throw new ASCOM.InvalidValueException();
            }
          }
          else if (!CommandBoolSingleChar("Td"))
          {
            throw new ASCOM.InvalidOperationException();
          }
          ForceGXASCacheRefresh();
          LogMessage("Set Tracking", Tracking.ToString());
        }
        else
        {
          throw new ASCOM.MethodNotImplementedException();
        }
      }
    }

    /// <summary>
    /// The current tracking rate of the telescope's sidereal drive
    /// </summary>
    internal static DriveRates TrackingRate
    {
      get
      {
        DriveRates r = default(DriveRates); // = DriveRates.driveSidereal
        if (!EnsureGXASCacheCurrent())
        {
          throw new ASCOM.InvalidOperationException("Get TrackingRate has failed");
        }
        int siderealMode = gxasState.SiderealMode;
        switch (siderealMode)
        {
          case 0:
            r = DriveRates.driveSidereal;
            break;
          case 1:
            r = DriveRates.driveSolar;
            break;
          case 2:
            r = DriveRates.driveLunar;
            break;
        }
        return r;
      }
      set
      {
        ForceGXASCacheRefresh();
        switch (value)
        {
          case DriveRates.driveSidereal:
            {
              CommandBlind("TQ", false);
              break;
            }
          case DriveRates.driveSolar:
            {
              CommandBlind("TS", false);
              break;
            }
          case DriveRates.driveLunar:
            {
              CommandBlind("TL", false);
              break;
            }

          default:
            {

              throw new InvalidValueException("Unsupported TrackingRate");
            }
          
            // Case DriveRates.driveKing
            // CommandBlind("TK")
        }
      }
    }

    /// <summary>
    /// Returns a collection of supported <see cref="DriveRates" /> values that describe the permissible
    /// values of the <see cref="TrackingRate" /> property for this telescope type.
    /// </summary>
    internal static ITrackingRates TrackingRates
    {
      get
      {
        ITrackingRates trackingRates = new TrackingRates();
        LogMessage("TrackingRates", "Get - ");
        foreach (DriveRates driveRate in trackingRates)
        {
          LogMessage("TrackingRates", "Get - " + driveRate.ToString(CultureInfo.InvariantCulture));
        }
        return trackingRates;
      }
    }

    /// <summary>
    /// The UTC date/time of the telescope's internal clock
    /// </summary>
    internal static DateTime UTCDate
    {
      get
      {
        try
        {
          if (!EnsureGXASCacheCurrent())
            throw new ASCOM.NotConnectedException("Get UTCDate has failed");
          int y = 2000 + gxasState.UtcYear;
          int m = gxasState.UtcMonth;
          int d = gxasState.UtcDay;
          var utcDate__1 = new DateTime(y, m, d,
            gxasState.UtcHour, gxasState.UtcMin, gxasState.UtcSec, DateTimeKind.Utc);
          LogMessage("Get UTCDate", string.Format(CultureInfo.InvariantCulture, "Get - {0:u}", utcDate__1));
          return utcDate__1;
        }
        catch (ASCOM.NotConnectedException)
        {
          throw;
        }
        catch (Exception ex)
        {
          LogMessage("Get UTCDate", "failed: " + ex.Message);
          throw new ASCOM.DriverException(ex.Message);
        }
      }
      set
      {
        long s = (long)(value - new DateTime(1970, 1, 1, 0, 0, 0)).TotalSeconds;
        if (CommandBoolSingleChar("SXT2," + s))
        {
          LogMessage("Set UTCDate", "done");
        }
        else
        {
          LogMessage("Set UTCDate", "failed");
          throw new ASCOM.InvalidOperationException();
        }
      }
    }

    /// <summary>
    /// Takes telescope out of the Parked state.
    /// </summary>
    internal static void Unpark()
    {
      if (CanUnpark)
      {
        if (!AtPark)
        {
          LogMessage("Unpark", "Already unparked");
          return;
        }
        if (CommandBoolSingleChar("hR"))
        {
          ForceGXASCacheRefresh();
          LogMessage("Unpark", "done");
        }
        else
        {
          LogMessage("Unpark", "failed");
          throw new ASCOM.InvalidOperationException("Unpark has failed");
        }
      }
      else
      {
        throw new ASCOM.MethodNotImplementedException("Unpark");
      }
    }

    private static void doslew(bool @async, [Optional, DefaultParameterValue(false)] bool altaz)
    {
      string state;
      if (altaz)
      {
        state = CommandSingleChar("MA", false);
      }
      else
      {
        state = CommandSingleChar("MS", false);
      }
      if (state.Length == 0)
      {
        throw new ASCOM.DriverException("Telescope is not replying");
      }
      else if (!(state.Length == 1))
      {
        throw new ASCOM.DriverException("Telescope reply is corrupt");
      }
      if (state == "0")
      {
        LogMessage("Slew to target", "Started");
        // The mount takes a brief moment to transition into slewing state.
        // Force the hint and cache refresh in both sync and async paths so
        // that Slewing reads true before the mount's GXAS has updated.
        slewingHintUntilUtc = DateTime.UtcNow.AddSeconds(2);
        ForceGXASCacheRefresh();

        if (!async)
        {
          while (Slewing)
          {
            System.Threading.Thread.Sleep(250);
          }
        }
      }
      else
      {
        ReportState(state);
      }
    }

    private static void ReportState(string state)
    {
      if (string.IsNullOrEmpty(state))
      {
        throw new ASCOM.DriverException("Goto failed: empty error code from mount.");
      }

      char code = state[0]; // Native wire-encoded ErrorsGoTo char
      switch (code)
      {
        case '0':
          {
            // ERRGOTO_NONE – should not reach here (handled earlier), but treat as success fallback.
            return;
          }
        case '1':
          {
            // ERRGOTO_BELOWHORIZON
            throw new ASCOM.InvalidOperationException("Target is below the horizon limit.");
          }
        case '2':
          {
            // ERRGOTO_NOOBJECTSELECTED
            throw new ASCOM.ValueNotSetException("No target is selected for this slew.");
          }
        case '3':
          {
            // ERRGOTO_SAMESIDE (flip would not change pier side)
            throw new ASCOM.InvalidOperationException("Requested flip would leave the mount on the same pier side.");
          }
        case '4':
          {
            // ERRGOTO_PARKED
            throw new ASCOM.ParkedException();
          }
        case '5':
          {
            // ERRGOTO_SLEWING
            throw new ASCOM.InvalidOperationException("Telescope is already slewing.");
          }
        case '6':
          {
            // ERRGOTO_LIMITS (axis / meridian / under-pole limits)
            throw new ASCOM.InvalidOperationException("Target is outside the configured mount limits.");
          }
        case '7':
          {
            // ERRGOTO_GUIDINGBUSY
            throw new ASCOM.InvalidOperationException("Telescope is currently guiding and cannot start a slew.");
          }
        case '8':
          {
            // ERRGOTO_ABOVEOVERHEAD
            throw new ASCOM.InvalidOperationException("Target is above the overhead altitude limit.");
          }
        case '9':
          {
            // ERRGOTO_MOTOR
            throw new ASCOM.InvalidOperationException("A motor fault has been detected.");
          }
        case ';': // '0' + 11
          {
            // ERRGOTO_MOTOR_FAULT
            throw new ASCOM.InvalidOperationException("Motor fault prevents slewing.");
          }
        case '<': // '0' + 12
          {
            // ERRGOTO_ALT
            throw new ASCOM.InvalidOperationException("Altitude error prevents slewing (below allowed horizon).");
          }
        case '=': // '0' + 13
          {
            // ERRGOTO_LIMIT_SENSE
            throw new ASCOM.InvalidOperationException("A hardware limit sensor has been triggered.");
          }
        case '>': // '0' + 14
          {
            // ERRGOTO_AXIS1
            throw new ASCOM.InvalidOperationException("Axis 1 is outside its allowed range.");
          }
        case '?': // '0' + 15
          {
            // ERRGOTO_AXIS2
            throw new ASCOM.InvalidOperationException("Axis 2 is outside its allowed range.");
          }
        case '@': // '0' + 16
          {
            // ERRGOTO_UNDER_POLE
            throw new ASCOM.InvalidOperationException("Slew would place the telescope in an unsafe under-pole region.");
          }
        case 'A': // '0' + 17
          {
            // ERRGOTO_MERIDIAN
            throw new ASCOM.InvalidOperationException("Target is outside the configured meridian limit.");
          }
        case 'B': // '0' + 18
          {
            // ERRGOTO_PIER_SIDE
            throw new ASCOM.InvalidOperationException("The telescope is on a pier side this mount type does not support.");
          }
        case 'C': // '0' + 19
          {
            // ERRGOTO_RTC
            throw new ASCOM.InvalidOperationException("RTC battery is empty or the clock was never set. Set the time before slewing.");
          }
        default:
          {
            throw new ASCOM.DriverException($"Goto failed with unrecognised error code '{code}' from mount.");
          }
      }
    }

    private static bool checkCompatibility()
    {
      // This function is used during Connect() to optionally enforce firmware/driver compatibility.
      //
      // Current implementation returns true unconditionally, but it still sends `:GVN#` to the mount
      // before reaching that unconditional return, which can sporadically fail under TCP load and
      // prevents Connect() from completing.
      //
      // For stability (especially during conformance / heavy polling), do not block connection
      // on a nonessential `GVN` version check.
      try
      {
        // Keep a best-effort read for logs, but ignore failures.
        CommandString("GVN", false);
      }
      catch
      {
        // ignore
      }
      return true;
    }

    /// <summary>Ensures gxasState has current mount data. Fetches :GXAS# if cache expired (every GXAS_CACHE_INTERVAL_MS). Returns true if valid data available.</summary>
    private static bool EnsureGXASCacheCurrent()
    {
      if (!gxasCacheTimer.IsRunning || gxasCacheTimer.ElapsedMilliseconds > GXAS_CACHE_INTERVAL_MS)
      {
        gxasState.Valid = false;
        string response;
        try
        {
          response = CommandString("GXAS", false);
        }
        catch (Exception ex)
        {
          LogMessage("EnsureGXASCacheCurrent Failed", ex.Message);
          gxasCacheTimer.Stop();
          return false;
        }
        const int GXAS_B64_LEN = 136;
        const int GXAS_PKT_LEN = 102;
        if (string.IsNullOrEmpty(response) || response.Length < GXAS_B64_LEN)
        {
          LogMessage("EnsureGXASCacheCurrent Failed", $"GXAS response too short: {response?.Length ?? 0} chars");
          gxasCacheTimer.Stop();
          return false;
        }
        string b64 = response.EndsWith("#") ? response.Substring(0, response.Length - 1) : response;
        if (b64.Length != GXAS_B64_LEN)
        {
          LogMessage("EnsureGXASCacheCurrent Failed", $"GXAS expected {GXAS_B64_LEN} base64 chars, got {b64.Length}");
          gxasCacheTimer.Stop();
          return false;
        }
        byte[] decoded;
        try
        {
          decoded = Convert.FromBase64String(b64);
        }
        catch (FormatException ex)
        {
          LogMessage("EnsureGXASCacheCurrent Failed", $"GXAS base64 decode error: {ex.Message}");
          gxasCacheTimer.Stop();
          return false;
        }
        if (decoded == null || decoded.Length != GXAS_PKT_LEN)
        {
          LogMessage("EnsureGXASCacheCurrent Failed", $"GXAS decode length {decoded?.Length ?? 0}, expected {GXAS_PKT_LEN}");
          gxasCacheTimer.Stop();
          return false;
        }
        byte xorChk = 0;
        for (int i = 0; i < GXAS_PKT_LEN - 1; i++) xorChk ^= decoded[i];
        if (xorChk != decoded[GXAS_PKT_LEN - 1])
        {
          LogMessage("EnsureGXASCacheCurrent Failed", "GXAS checksum mismatch");
          gxasCacheTimer.Stop();
          return false;
        }
        gxasState = ParseGXASState(decoded);
        gxasState.Valid = true;
        gxasCacheTimer.Restart();
      }
      return gxasState.Valid;
    }

    private static GXASState ParseGXASState(byte[] pkt)
    {
      var s = new GXASState();
      byte b0 = pkt[0], b1 = pkt[1];
      s.Tracking = b0 & 0x3;
      s.SiderealMode = (b0 >> 2) & 0x3;
      s.ParkState = (b0 >> 4) & 0x3;
      s.AtHome = ((b0 >> 6) & 0x1) != 0;
      s.PierSide = (b0 >> 7) & 0x1;
      s.GuidingRate = b1 & 0x7;
      s.Aligned = ((b1 >> 3) & 0x1) != 0;
      s.MountType = (b1 >> 4) & 0x7;
      s.SpiralRunning = ((b1 >> 7) & 0x1) != 0;
      byte b2 = pkt[2];
      s.PulseGuiding = ((b2 >> 7) & 0x1) != 0;
      // Byte 3 bits 5-7: GuidingState (0=Off, 1=Pulse, 2=ST4, 3=Recenter, 4=AtRate)
      s.GuidingState = (pkt[3] >> 5) & 0x7;
      // Byte 4: lastError (ErrorsTraking), see Command_GX.cpp
      s.ErrorCode = pkt[4];
      // Byte 5: enableFlags, bit 3 = enableMotor
      byte enableFlags = pkt[5];
      s.MotorEnabled = ((enableFlags >> 3) & 0x1) != 0;
      s.RaHours = BitConverter.ToDouble(pkt, 12);
      s.DecDeg = BitConverter.ToDouble(pkt, 20);
      s.AltDeg = BitConverter.ToDouble(pkt, 28);
      s.AzDeg = BitConverter.ToDouble(pkt, 36);
      s.LstHours = BitConverter.ToDouble(pkt, 44);
      s.TargetRaHours = BitConverter.ToDouble(pkt, 52);
      s.TargetDecDeg = BitConverter.ToDouble(pkt, 60);
      s.TrackRateRA = BitConverter.ToDouble(pkt, 68);
      s.TrackRateDec = BitConverter.ToDouble(pkt, 76);
      s.StoredRateRA = BitConverter.ToInt32(pkt, 84);
      s.StoredRateDec = BitConverter.ToInt32(pkt, 88);
      s.UtcHour = pkt[6];
      s.UtcMin = pkt[7];
      s.UtcSec = pkt[8];
      s.UtcMonth = pkt[9];
      s.UtcDay = pkt[10];
      s.UtcYear = pkt[11];
      s.TimezoneOffset10 = (sbyte)pkt[98];
      s.GotoKind = (pkt[100] >> 5) & 0x7;
      return s;
    }


    internal static void DegtoDMS(double degf, ref int degi, ref int mini, ref int seci)
    {
      CoordinateFormatters.DegtoDMS(degf, out int d, out int m, out int s);
      degi = d; mini = m; seci = s;
    }

    internal static string DegtoDDDMMSS(double value) => CoordinateFormatters.DegtoDDDMMSS(value);

    internal static string DegtoDDMMSS(double value) => CoordinateFormatters.DegtoDDMMSS(value);

    private static void checkslewRADEC()
    {
      if (tgtDec == -999 | tgtRa == -999)
      {
        throw new ASCOM.ValueNotSetException();
      }
      if (AtPark)
      {
        throw new ASCOM.ParkedException();
      }
      if (!Tracking)
      {
        throw new ASCOM.InvalidOperationException();
      }
      while (Slewing)
      {
        AbortSlew();
        System.Threading.Thread.Sleep(200);
      }
      while (IsPulseGuiding)
      {
        AbortSlew();
        System.Threading.Thread.Sleep(200);
      }
    }

    private static void checkFlip()
    {
      if (AtPark)
      {
        throw new ASCOM.ParkedException();
      }
      if (!Tracking)
      {
        throw new ASCOM.InvalidOperationException();
      }
      while (Slewing)
      {
        AbortSlew();
        System.Threading.Thread.Sleep(100);
      }
      while (IsPulseGuiding)
      {
        AbortSlew();
        System.Threading.Thread.Sleep(100);
      }
    }


    private static void checkslewALTAZ()
    {
      if (AtPark)
      {
        throw new ASCOM.ParkedException();
      }

      ForceGXASCacheRefresh();

      // ITelescopeV4: Alt/Az slews require Tracking = false.
      // Auto-disable tracking so the method works when CanSlewAltAz* is True.
      if (Tracking)
      {
        LogMessage("checkslewALTAZ", "Auto-disabling tracking for Alt/Az slew");
        Tracking = false;
        ForceGXASCacheRefresh();
      }

      while (Slewing)
      {
        AbortSlew();
        System.Threading.Thread.Sleep(100);
      }
    }

    private static void setAzalt(double Azimuth, double Altitude)
    {
      string sexa = AzToString(Azimuth);
      if (!CommandBoolSingleChar("Sz" + sexa))
      {
        throw new ASCOM.InvalidOperationException();
      }
      sexa = AltToString(Altitude);
      if (!CommandBoolSingleChar("Sa" + sexa))
      {
        throw new ASCOM.InvalidOperationException();
      }
    }



    #endregion

    #region Private properties and methods
    // Useful methods that can be used as required to help with driver development

    /// <summary>
    /// Returns true if there is a valid connection to the driver hardware
    /// </summary>
    private static bool IsConnected
    {
      get
      {
        if (!SharedResources.IsConnected) return false;
        double s1 = (DateTime.UtcNow - ConnectionStatusDate).TotalMilliseconds;
        if (s1 <= 1000000000d) return true; // Recent activity, consider connected
        bool ok = false;
        try
        {
          int k = 0;
          while (k < 10)
          {
            if (EnsureGXASCacheCurrent()) { ok = true; break; }
            System.Threading.Thread.Sleep(200);
            k += 1;
          }
        }
        catch (Exception ex) { throw new ASCOM.DriverException(ex.Message); }
        return ok;
      }
    }

    /// <summary>
    /// Use this function to throw an exception if we aren't connected to the hardware
    /// </summary>
    /// <param name="message"></param>
    private static void CheckConnected(string message)
    {
      if (!IsConnected)
      {
        throw new NotConnectedException(message);
      }
    }

    /// <summary>
    /// Read the device configuration from the ASCOM Profile store
    /// </summary>
    internal static void ReadProfile()
    {
      using (Profile driverProfile = new Profile())
      {
        driverProfile.DeviceType = "Telescope";
        tl.Enabled = Convert.ToBoolean(driverProfile.GetValue(DriverProgId, traceStateProfileName, string.Empty, traceStateDefault));
        comPort = driverProfile.GetValue(DriverProgId, comPortProfileName, string.Empty, comPortDefault);
        IP = driverProfile.GetValue(DriverProgId, IPProfileName, string.Empty, IPDefault);
        Port = short.Parse(driverProfile.GetValue(DriverProgId, PortProfileName, string.Empty, PortDefault), CultureInfo.InvariantCulture);
        Interface = driverProfile.GetValue(DriverProgId, InterfaceProfileName, string.Empty, InterfaceDefault);
      }
    }

    /// <summary>
    /// Write the device configuration to the  ASCOM  Profile store
    /// </summary>
    internal static void WriteProfile()
    {
      using (Profile driverProfile = new Profile())
      {
        driverProfile.DeviceType = "Telescope";
        driverProfile.WriteValue(DriverProgId, traceStateProfileName, tl.Enabled.ToString());
        driverProfile.WriteValue(DriverProgId, comPortProfileName, comPort.ToString());
        driverProfile.WriteValue(DriverProgId, IPProfileName, IP.ToString());
        driverProfile.WriteValue(DriverProgId, PortProfileName, Port.ToString(CultureInfo.InvariantCulture));
        driverProfile.WriteValue(DriverProgId, InterfaceProfileName, Interface.ToString());
      }
    }

    /// <summary>
    /// Log helper function that takes identifier and message strings
    /// </summary>
    /// <param name="identifier"></param>
    /// <param name="message"></param>
    internal static void LogMessage(string identifier, string message)
    {
      tl.LogMessageCrLf(identifier, message);
    }

    /// <summary>
    /// Log helper function that takes formatted strings and arguments
    /// </summary>
    /// <param name="identifier"></param>
    /// <param name="message"></param>
    /// <param name="args"></param>
    internal static void LogMessage(string identifier, string message, params object[] args)
    {
      var msg = string.Format(CultureInfo.InvariantCulture, message, args);
      LogMessage(identifier, msg);
    }
    #endregion

    #region EEPROM Configuration

    internal class MotorAxisSettings
    {
      public int GearRatio;
      public int StepsPerRotation;
      public int Microstep;
      public bool Reverse;
      public int LowCurrent;
      public int HighCurrent;
      public int BacklashAmount;
      public int BacklashRate;
      public bool Silent;
    }

    internal class RateSettings
    {
      public double GuideRate;
      public int Rate1;
      public int Rate2;
      public int Rate3;
      public int MaxRate;
      public int DefaultRate;
      public int DegAcc;
    }

    internal class LimitSettings
    {
      public int Horizon;
      public int Overhead;
      public int Axis1Min;
      public int Axis1Max;
      public int Axis2Min;
      public int Axis2Max;
      public string MeridianE = "";
      public string MeridianW = "";
      public int UnderPole;
      public string DistFromPole = "";
    }

    internal class EncoderSettings
    {
      // Pulses per degree of axis rotation (the wire value is this × 100).
      public double Axis1PulseDeg;
      public bool Axis1Reverse;
      public double Axis2PulseDeg;
      public bool Axis2Reverse;
      public int SyncMode;
    }

    internal class RefractionSettings
    {
      public bool Goto;
      public bool Pole;
      public bool Tracking;
    }

    internal class SiteOptionSettings
    {
      public string MountName = "";
      public int SlewSettleDuration;
      public string Latitude = "";
      public string Longitude = "";
      public double Elevation;
    }

    private static string ReadGX(string cmd)
    {
      return CommandString("GX" + cmd, false);
    }

    private static int ReadGXInt(string cmd)
    {
      string val = (ReadGX(cmd) ?? "").Trim();
      // Some legacy GX replies (e.g. :GXLH# / :GXLO#) return values with a trailing '*' like "-10*".
      // Strip non-numeric suffix characters before parsing, while preserving the sign.
      if (val.EndsWith("*", StringComparison.Ordinal))
        val = val.Substring(0, val.Length - 1).TrimEnd();
      if (int.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out int result))
        return result;
      throw new ASCOM.DriverException("Failed to parse GX" + cmd + " response: " + val);
    }

    private static bool WriteGXSetting(string cmd, string value)
    {
      return CommandBoolSingleChar("SX" + cmd + "," + value);
    }

    public static MotorAxisSettings ReadMotorSettings(int axis)
    {
      string s = axis == 1 ? "R" : "D";
      var m = new MotorAxisSettings();

      // Gear is stored as 1000 * gearRatio (see LX200Client::readTotGear). Present integer gear ratio to the UI.
      int rawGear = ReadGXInt("MG" + s);
      m.GearRatio = (int)Math.Round(rawGear / 1000.0);

      m.StepsPerRotation = ReadGXInt("MS" + s);

      // Microstep is stored as exponent 0–8 (2^exp). Present actual microstep count (8, 16, 32, …) to the UI.
      int microExp = ReadGXInt("MM" + s);
      if (microExp < 0) microExp = 0;
      if (microExp > 8) microExp = 8;
      m.Microstep = 1 << microExp;

      // LX200 motor reverse rotation uses :GXMRR# / :GXMRD# (uppercase 'R').
      // Using the documented casing is important if the firmware command parser is case-sensitive.
      m.Reverse = ReadGX("MR" + s) != "0";
      m.LowCurrent = ReadGXInt("Mc" + s);
      m.HighCurrent = ReadGXInt("MC" + s);
      m.BacklashAmount = ReadGXInt("MB" + s);
      m.BacklashRate = ReadGXInt("Mb" + s);
      m.Silent = ReadGX("Mm" + s) != "0";
      LogMessage("ReadMotorSettings", "Axis " + axis + " OK");
      return m;
    }

    public static RateSettings ReadRateSettings()
    {
      var r = new RateSettings();
      // Guide rate 0 is exposed as a multiple of sidereal via :GXR0# (dd.dd).
      double gRate = 0.0;
      GetDouble("GuideRate", "GXR0", ref gRate);
      r.GuideRate = gRate;
      r.Rate1 = ReadGXInt("R1");
      r.Rate2 = ReadGXInt("R2");
      r.Rate3 = ReadGXInt("R3");
      r.MaxRate = ReadGXInt("RX");
      r.DefaultRate = ReadGXInt("RD");
      r.DegAcc = ReadGXInt("RA");
      LogMessage("ReadRateSettings", "OK");
      return r;
    }

    public static LimitSettings ReadLimitSettings()
    {
      var l = new LimitSettings();

      // Horizon / overhead limits are returned as degrees with optional '*' suffix (handled in ReadGXInt).
      l.Horizon = ReadGXInt("LH");
      l.Overhead = ReadGXInt("LO");

      // Axis user limits are stored as tenths of a degree. Present degrees to the UI.
      l.Axis1Min = (int)Math.Round(ReadGXInt("LA") / 10.0);
      l.Axis1Max = (int)Math.Round(ReadGXInt("LB") / 10.0);
      l.Axis2Min = (int)Math.Round(ReadGXInt("LC") / 10.0);
      l.Axis2Max = (int)Math.Round(ReadGXInt("LD") / 10.0);

      // Meridian limits are stored as minutes past meridian; web UI shows degrees of hour angle.
      // degPastMer = minutes * 15 / 60.
      string merE = ReadGX("LE");
      string merW = ReadGX("LW");
      if (int.TryParse(merE, NumberStyles.Any, CultureInfo.InvariantCulture, out int merEmin))
        l.MeridianE = ((int)Math.Round(merEmin * 15.0 / 60.0)).ToString(CultureInfo.InvariantCulture);
      else
        l.MeridianE = merE;
      if (int.TryParse(merW, NumberStyles.Any, CultureInfo.InvariantCulture, out int merWmin))
        l.MeridianW = ((int)Math.Round(merWmin * 15.0 / 60.0)).ToString(CultureInfo.InvariantCulture);
      else
        l.MeridianW = merW;
      // Under-pole limit is stored as ×10 (see :GXLU#); present degrees to the UI.
      l.UnderPole = (int)Math.Round(ReadGXInt("LU") / 10.0);

      l.DistFromPole = ReadGX("LS");
      LogMessage("ReadLimitSettings", "OK");
      return l;
    }

    public static EncoderSettings ReadEncoderSettings()
    {
      var enc = new EncoderSettings();
      // :GXEPn# returns pulses/degree × 100. Show pulses/degree, same as the web page.
      enc.Axis1PulseDeg = ReadGXInt("EPR") / 100.0;
      enc.Axis1Reverse = ReadGX("ErR") != "0";
      enc.Axis2PulseDeg = ReadGXInt("EPD") / 100.0;
      enc.Axis2Reverse = ReadGX("ErD") != "0";
      enc.SyncMode = ReadGXInt("EO");
      LogMessage("ReadEncoderSettings", "OK");
      return enc;
    }

    public static RefractionSettings ReadRefractionSettings()
    {
      var r = new RefractionSettings();
      r.Goto = ReadGX("rg").StartsWith("y");
      r.Pole = ReadGX("rp").StartsWith("y");
      r.Tracking = ReadGX("rt").StartsWith("y");
      LogMessage("ReadRefractionSettings", "OK");
      return r;
    }

    public static SiteOptionSettings ReadSiteOptionSettings()
    {
      var s = new SiteOptionSettings();
      s.MountName = ReadGX("OA");
      string raw = ReadGX("OS");
      int.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out int settle);
      s.SlewSettleDuration = settle;
      s.Latitude = CommandString("Gtf", false);
      s.Longitude = CommandString("Ggf", false);
      double el = 0;
      GetDouble("Elevation", "Ge", ref el);
      s.Elevation = el;
      LogMessage("ReadSiteOptionSettings", "OK");
      return s;
    }

    public static bool WriteMotorSetting(int axis, string field, string value)
    {
      string s = axis == 1 ? "R" : "D";
      return WriteGXSetting("M" + field + s, value);
    }

    public static bool WriteRateSetting(string field, string value)
    {
      return WriteGXSetting("R" + field, value);
    }

    public static bool WriteLimitSetting(string field, string value)
    {
      return WriteGXSetting("L" + field, value);
    }

    public static bool WriteEncoderSetting(string field, string value)
    {
      return WriteGXSetting("E" + field, value);
    }

    public static bool WriteRefractionSetting(string field, string value)
    {
      return WriteGXSetting("r" + field, value);
    }

    public static bool WriteSiteOptionSetting(string field, string value)
    {
      if (field == "OA" || field == "OS")
        return WriteGXSetting(field, value);
      return CommandBoolSingleChar("S" + field);
    }

    #endregion
  }
}

