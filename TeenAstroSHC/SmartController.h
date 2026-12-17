#pragma once
#include <Arduino.h>
#include <LX200Client.h>
#include <LX200Navigation.h>
#include <u8g2_ext.h>
#include <TeenAstroPad.h>

// Platform-specific serial port alias (MainUnit link)
#ifdef ARDUINO_LOLIN_C3_MINI
#define Ser Serial1
#elif defined(ARDUINO_LOLIN_S3_MINI) || defined(ARDUINO_ESP32S3_DEV)
#define Ser Serial0
#else
#define Ser Serial
#endif


// Dual-core S3: UI (buttons, OLED, menus) on core 0; MainUnit UART, web,
// TCP bridge and Alpaca on core 1 (Arduino loop task).
#if defined(ARDUINO_ARCH_ESP32) && !defined(EMU_SHC) && !defined(CONFIG_FREERTOS_UNICORE) && \
    (defined(ARDUINO_LOLIN_S3_MINI) || defined(ARDUINO_ESP32S3_DEV))
#define SHC_DUAL_CORE
#define SHC_LINK_CORE      0
#define SHC_LINK_STACK     16384
// Idle priority: a long busy request (OTA upload) must still let the core-0
// idle task run, or the task watchdog resets the SHC.
#define SHC_LINK_PRIORITY  0
#define SHC_LINK_LOST_MS   10000UL
// Defined in SmartController.cpp. Kept out of the .ino so the Arduino
// prototype generator does not emit a static declaration on ESP8266,
// where this block is not compiled.
void startDualCore();
#endif

#include "ShcVersion.h"

#define NUMPAGES 9
class SmartHandController
{
public:
  enum OLED
  {
    OLED_SH1106, OLED_SSD1306, OLED_SSD1309
  };
  // Boot prompt and Settings → Display → Model share this list.
  // EEPROM_DISPLAYMODEL stores the line number (1..oledModelCount). Other values are unset.
  static const char* oledModelList() { return "SH1106\nSSD1306\nSSD1309"; }
  static const uint8_t oledModelCount = 3;
  void setClient(LX200Client& client) { m_client = &client; }
  LX200Client& client() { return *m_client; }
  void setup(const char version[], const int pin[7], const bool active[7], const int SerialBaud, const OLED model, const uint8_t nSubmodel);
  void update();
private:
  LX200Client* m_client = nullptr;
  void getNextpage();
  void updateAlign(bool moving);
  void updatePushing(bool moving);
  enum PAGES
  {
    P_RADEC, P_HADEC , P_ALTAZ, P_PUSH, P_TIME, P_AXIS_STEP, P_AXIS_DEG, P_FOCUSER, P_ALIGN
  };
  enum MENU_RESULT
  {
    MR_OK, MR_CANCEL, MR_QUIT
  };
  struct pageInfo
  {
    PAGES p;
    bool show;
  };
  U8G2_EXT *display = NULL;
  Pad buttonPad;
  char _version[20] = "Version ?";
  bool sleepDisplay = false;
  bool lowContrast = false;
  bool powerCycleRequired = false;
  bool buttonCommand = false;
  bool Move[6] = { false, false, false, false, false, false };
  bool SHCrotated = false;
  bool SHCvisitor = false;
  uint8_t displayT1;
  uint8_t displayT2;
  uint8_t maxContrast;
  uint8_t num_supported_display;
  float  FocuserPos;
  unsigned long lastpageupdate = millis();
  unsigned long time_last_action = millis();
  unsigned long top = millis();
  bool forceDisplayoff = false;
  bool focuserlocked = false;
  bool telescoplocked = false;
  pageInfo pages[NUMPAGES] = { {P_RADEC,false}, {P_HADEC,false}, {P_ALTAZ,false}, {P_PUSH,false}, {P_TIME,false}, {P_AXIS_STEP,false}, {P_AXIS_DEG,false}, {P_FOCUSER,false}, {P_ALIGN,false} };
  byte current_page = 0;
  bool exitMenu = false;
  
  long angleRA = 0;
  long angleDEC = 0;
  void manualMove(bool &moving);
  void drawIntro();
  void showStartupButtons(const int pin[7], const bool active[7]);
  void updateMainDisplay(PAGES page);
  void tickButtons();
  bool buttonPressed();
  /// duration < 0: wait for a key. \p settleMs ignores keys for that long first,
  /// so the key that opened the screen cannot dismiss it.
  void waitForDismiss(int settleMs);
  bool isSleeping();
  void resetSHC();
  void menuTelActionGoto();
  void menuTelActionPushTo();
  void menuTelActionPushToGoto();
  void menuSpeedRate();
  /// One step of the recenter rate (Guiding … Max). F+ passes true, F- passes false.
  void increaseSpeed(bool increase);
  /// During align recenter: long Shift (alone or +N/S) → Set Speed. Returns true if handled.
  bool handleAlignRecenterSpeed();
  void acceptAlignStar();
  void menuReticule();
  void showReticuleFinder();
  void drawReticule();
  void menuTrack();

  uint8_t current_selection_filter = 1;
  uint8_t current_selection_filter_con = 1;
  uint8_t current_selection_filter_horizon = 1;
  uint8_t current_selection_filter_zenith = 1;
  uint8_t current_selection_filter_type = 1;
  uint8_t current_selection_filter_byMag = 1;
  uint8_t current_selection_filter_dsoMag = 1;
  uint8_t current_selection_filter_nearby = 1;
  uint8_t current_selection_filter_dblmin = 1;
  uint8_t current_selection_filter_dblmax = 1;
  uint8_t current_selection_filter_varmax = 1;
  uint8_t current_selection_filter_stars = 1;
  uint8_t current_selection_filter_deep = 1;
  // Catalog last opened. Constellation is not kept with the other filters:
  // its list is the constellations still present under those filters.
  int8_t m_filterCatalog = -1;



  MENU_RESULT menuSyncGoto(NAV mode);
  MENU_RESULT menuCoordinates(NAV mode);
  MENU_RESULT menuPier();
  /// 0 cancelled, 1 east, 2 west, PIER_PICK_MOUNT when the mount type has one side (alt-az).
  static const uint8_t PIER_PICK_MOUNT = 3;
  uint8_t pickPierSide();
  bool sendPierSide(uint8_t choice);
  MENU_RESULT menuSpirale();
  MENU_RESULT subMenuSyncGoto(NAV mode, int subMenuNum);
  MENU_RESULT menuCatalog(NAV mode, int number);
  /// \p rateAlign when true, score stars for alignment suitability (*…****)
  /// and hide stars already measured in this session.
  MENU_RESULT menuCatalogAlign(NAV mode, bool rateAlign = false);
  void noteAlignStar();
  void dropAlignStar();
  MENU_RESULT menuCatalogs(NAV mode);
  MENU_RESULT menuSolarSys(NAV mode);
  MENU_RESULT menuFilters();
  MENU_RESULT menuFilterStars();
  MENU_RESULT menuFilterDeepSky();
  int runMappedList(const char* title, int currentOrig, const char* list, const int* map, int n);
  void addStoredFilters(bool withCon);
  void setCatMgrFilters();
  MENU_RESULT menuFilterCon();
  MENU_RESULT menuFilterHorizon();
  MENU_RESULT menuFilterZenith();
  MENU_RESULT menuFilterType();
  MENU_RESULT menuFilterMag(uint8_t& sel);
  MENU_RESULT menuFilterByMag();
  MENU_RESULT menuFilterNearby();
  MENU_RESULT menuFilterDblMinSep();
  MENU_RESULT menuFilterDblMaxSep();
  MENU_RESULT menuFilterVarMaxPer();
  MENU_RESULT menuRADecNow(NAV mode);
  MENU_RESULT menuRADecJ2000(NAV mode);
  MENU_RESULT menuAltAz(NAV mode);
  MENU_RESULT menuAlignment();
  void menuKnownErrors();
  MENU_RESULT menuGearCheck();
  MENU_RESULT menuGearCheckStars();
  MENU_RESULT menuGearCheckRotate();
  MENU_RESULT menuGearCheckEq(bool gemSamePier);
  MENU_RESULT menuGearCheckAltAz();
  struct GearCheckLegResult
  {
    int primaryAxis = 1;
    double miss1Deg = 0;
    double miss2Deg = 0;
    double missPrimaryDeg = 0;
    double cmdPrimaryDeg = 0;
    float gearCfg = 0;
    float gearMeas = 0;
    bool gearValid = false;
  };
  bool gearCheckPrepareCatalog();
  bool gearCheckReadAxes(double& a1Deg, double& a2Deg);
  bool gearCheckWaitSlewSettled(int degrees);
  bool gearCheckRecenterAndMeasure(double& miss1Deg, double& miss2Deg,
                                   const char* prompt, bool wrapMiss);
  /// Named stars only, scored *…****. mountKind 0 equatorial, 1 alt-azimuth.
  MENU_RESULT gearCheckPickStar(NAV mode, int leg, int mountKind, bool gemSamePier,
                                const float* prevRa, const float* prevDec, int nPrev,
                                float& pickedRa, float& pickedDec);
  MENU_RESULT gearCheckRunLeg(const char* pickPrompt, int primaryAxis, int leg,
                              int mountKind, bool gemSamePier,
                              float* histRa, float* histDec, int& nHist,
                              GearCheckLegResult& out);
  void gearCheckReport(const GearCheckLegResult& leg1, const GearCheckLegResult& leg2,
                       const char* label1, const char* label2);

  bool SelectStarAlign();
  void showAlignmentResult();
  /// RMS (when a rigid fit has one), then W / MA / ME, then head geometry.
  void showAlignErrorReport(int settleMs);
  float m_alignRa[6] = {};
  float m_alignDec[6] = {};
  uint8_t m_alignPicked = 0;
  /// Catalog index to reopen after a broken/aborted alignment goto; -1 = none.
  long m_alignResumeIndex = -1;

  void menuTelSettings();
  void menuSHCSettings();
  void menuTimeAndSite();
  void menuDateAndTime();
  void menuMount();
  void menuMotors();
  void MenuRates();
  void MenuDefaultSpeed();

  void MenuTracking();
  void MenuTrackingCorrection();
  void MenuTrackingRefraction();
  void MenuTrackingAlignment();
  void menuMountType();
  void MenuRefraction();
  void MenuRefractionForGoto();
  void menuPolarAlignment();
  void menuMotor(uint8_t idx);
  void menuAcceleration();
  void menuMaxRate();
  void menuGuideRate();
  void menuSettleTime();
  void menuRate(int r);
  void menuTrackRate();
  void menuSetDriftRate(int axis);
  void menuSite();
  void menuSites();
  void menuLocalTime();
  void menuLocalTimeZone();
  void menuFocuserAction();
  void menuFocuserSettings();
  void menuFocuserConfig();
  void menuFocuserMotor();
  void menuFocuserInfo();
  void menuEfinder();
  void waitPlateAlign();
  bool waitEfinderResult(char* out, int len);
  void menuDisplaySettings();
  uint8_t selectOledModel(uint8_t current);
  void menuDisplayActions();
  void menuContrast();
  void menuErgonomy();
  void menuButtonSpeed();
  void menuLocalDate();
  void menuLatitude();
  void menuLongitude();
  void menuElevation();
  void menuMainUnitInfo();
  void menuParkAndHome();
  void menuVisitor();
  void menuLimits();
  void menuEncoders();
  void menuAutoSyncEncoder();
  void menuCalibrationEncoder();
  void menuLimitGEM();
  void menuLimitAxis();
  void menuWifi();
  void menuWifiMode();
  void menuHorizon();
  void menuOverhead();
  void menuMeridian(bool east);
  void menuAxis(char mode);
  void menuUnderPole();
  #ifdef keepTrackingOnWhenFarFromPole
  void menuFarFromPole();
  #endif
  bool menuSetReverse(const uint8_t &axis);
  bool menuSetBacklash(const uint8_t &axis);
  bool menuSetBacklashRate(const uint8_t& axis);
  bool menuSetTotGear(const uint8_t &axis);
  bool menuSetStepPerRot(const uint8_t &axis);
  bool menuSetMicro(const uint8_t &axis);
  bool menuSetSilentStep(const uint8_t &axis);
  bool menuSetCurrent(const uint8_t &axis, bool high);
  bool menuSetEncoderPulsePerDegree(const uint8_t& axis);
  bool menuSetEncoderReverse(const uint8_t& axis);
  void DisplayMountSettings();
  void menuMounts();
  void DisplayAccMaxRateSettings();
  void DisplayMotorSettings(const uint8_t &axis);
  void DisplayMessage(const char* txt1, const char* txt2 = NULL, int duration = 0, int settleMs = 0);
  void DisplayLongMessage(const char* txt1, const char* txt2 = NULL, const char* txt3 = NULL, const char* txt4 = NULL, int duration = 0, int settleMs = 0);
  bool DisplayMessageLX200(LX200RETURN val, bool silentOk = true);
  /// Like DisplayMessageLX200 for :MF# — always shows T_FLIP on line 1 with a reason for every outcome.
  bool DisplayMessageMeridianFlip(LX200RETURN val);
};
