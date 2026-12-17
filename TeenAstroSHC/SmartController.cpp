
#include <TeenAstroMountStatus.h>
#include "SHC_text.h"
#include "SmartController.h"
#ifdef EMU_SHC
#include "u8g2_sdl2.h"
#endif
#ifndef SHC_I2C_SCL
#define SHC_I2C_SCL U8X8_PIN_NONE
#endif
#ifndef SHC_I2C_SDA
#define SHC_I2C_SDA U8X8_PIN_NONE
#endif

static void rebootSHC()
{
#if defined(ARDUINO_ARCH_ESP32)
  ESP.restart();
#elif defined(ESP8266)
  ESP.reset();
#endif
}

#ifdef SHC_DUAL_CORE
// Network work (web pages, TCP bridge, Alpaca) shares core 0 with the WiFi
// stack; the display and buttons keep core 1 to themselves in loop().
static void linkTask(void*)
{
  for (;;)
  {
    // Polled here even with WiFi off so the display core only reads the cache.
    ta_MountStatus.updateAllState();
    TeenAstroWifi::update();
    // Lets the core-0 idle task run so its watchdog stays fed.
    vTaskDelay(1);
  }
}

void startDualCore()
{
  TeenAstroWifi::setPumpedByTask(true);
  ta_MountStatus.setBackgroundPolling(true);
  xTaskCreatePinnedToCore(linkTask, "shcLink", SHC_LINK_STACK, nullptr, SHC_LINK_PRIORITY, nullptr, SHC_LINK_CORE);
}
#endif

void SmartHandController::setup(
  const char version[], 
  const int pin[7], 
  const bool active[7], 
  const int SerialBaud, 
  const OLED model,
  const uint8_t nSubmodel)
{
#if defined(SHC_SERIAL_RX) && defined(SHC_SERIAL_TX)
  Ser.begin(SerialBaud, SERIAL_8N1, SHC_SERIAL_RX, SHC_SERIAL_TX);
#elif defined(ARDUINO_LOLIN_C3_MINI)
  Ser.begin(SerialBaud, SERIAL_8N1, RX, TX);
#else
  Ser.begin(SerialBaud);
#endif
#if defined(ARDUINO_ARCH_ESP32) && !defined(EMU_SHC) && (defined(ARDUINO_LOLIN_S3_MINI) || defined(ARDUINO_ESP32S3_DEV))
  // UART0 is both the MainUnit link and the ESP-IDF log console: a WiFi or
  // socket error logged under network load corrupts the next LX200 command.
  esp_log_level_set("*", ESP_LOG_NONE);
  Ser.setDebugOutput(false);
#endif

  if (EEPROM.length() == 0)
#ifdef ARDUINO_D1_MINI32
    EEPROM.begin(512);
#else
    EEPROM.begin(1024);
#endif

  if (strlen(version) <= 19) strcpy(_version, version);

  //choose a 128x64 display supported by U8G2lib (if not listed below there are many many others in u8g2 library example Sketches)

  OLED chosen = model;
  uint8_t submodels = nSubmodel;
#if defined(ARDUINO_LOLIN_S3_MINI) || defined(ARDUINO_ESP32S3_DEV)
  // Unset (0 after factory reset, 0xFF on a blank chip) keeps the SH1106
  // driver only long enough to draw the model list, then reboots.
  {
    uint8_t storedModel = EEPROM.read(EEPROM_DISPLAYMODEL);
    if (storedModel == 1)
      chosen = OLED_SH1106;
    else if (storedModel == 2)
    {
      chosen = OLED_SSD1306;
      submodels = 1;
    }
    else if (storedModel == 3)
    {
      chosen = OLED_SSD1309;
      submodels = 2;
    }
  }
#endif

  num_supported_display = submodels;
  uint8_t submodel = EEPROM.read(EEPROM_DISPLAYSUBMODEL);
#ifdef EMU_SHC
  {
    extern U8G2_EXT_SDL2* g_sdlDisplay;
    auto* sdl = new U8G2_EXT_SDL2(U8G2_R0);
    sdl->initSDL("TeenAstro SHC Emulator");
    display = sdl;
    g_sdlDisplay = sdl;
  }
#else
  switch (chosen)
  {
  case OLED_SH1106:
    if (!(submodel < num_supported_display))
    {
      submodel = 0;
      EEPROM.write(EEPROM_DISPLAYSUBMODEL, 0);
    }
#if defined(SHC_USE_SW_I2C)
    if (submodel == 1)
      display = new U8G2_EXT_SH1106_128X64_WINSTAR_F_SW_I2C(U8G2_R0, i2cScl, i2cSda);
    else
      display = new U8G2_EXT_SH1106_128X64_NONAME_F_SW_I2C(U8G2_R0, i2cScl, i2cSda);
#else
    display = new U8G2_EXT_SH1106_128X64_NONAME_F_HW_I2C(U8G2_R0, U8X8_PIN_NONE, SHC_I2C_SCL, SHC_I2C_SDA);
#endif
    break;
  case OLED_SSD1306:
#if defined(SHC_USE_SW_I2C)
    display = new U8G2_EXT_SSD1306_128X64_NONAME_F_SW_I2C(U8G2_R0, i2cScl, i2cSda);
#else
    display = new U8G2_EXT_SSD1306_128X64_NONAME_F_HW_I2C(U8G2_R0, U8X8_PIN_NONE, SHC_I2C_SCL, SHC_I2C_SDA);
#endif
    break;
  case OLED_SSD1309:
    if (!(submodel < num_supported_display))
    {
      submodel = 0;
      EEPROM.write(EEPROM_DISPLAYSUBMODEL, 0);
    }
#if defined(SHC_USE_SW_I2C)
    if (submodel == 1)
      display = new U8G2_EXT_SSD1309_128X64_NONAME2_F_SW_I2C(U8G2_R0, i2cScl, i2cSda);
    else
      display = new U8G2_EXT_SSD1309_128X64_NONAME_F_SW_I2C(U8G2_R0, i2cScl, i2cSda);
#else
    if (submodel == 0)
      display = new U8G2_EXT_SSD1309_128X64_NONAME_F_HW_I2C(U8G2_R0, U8X8_PIN_NONE, SHC_I2C_SCL, SHC_I2C_SDA);
    else if (submodel == 1)
      display = new U8G2_EXT_SSD1309_128X64_NONAME2_F_HW_I2C(U8G2_R0, U8X8_PIN_NONE, SHC_I2C_SCL, SHC_I2C_SDA);
    else
      display = new U8G2_EXT_SSD1309_128X64_NONAME_F_HW_I2C(U8G2_R0, U8X8_PIN_NONE, SHC_I2C_SCL, SHC_I2C_SDA);
#endif
    break;
  }
#endif
#if defined(SHC_WITH_DISPLAY) && !defined(EMU_SHC)
  {
    bool subUsed = false;
#if defined(SHC_USE_SW_I2C)
    if (chosen == OLED_SH1106 || chosen == OLED_SSD1309)
      subUsed = true;
#else
    if (chosen == OLED_SSD1309)
      subUsed = true;
#endif
    uint8_t modelCode = 1;
    if (chosen == OLED_SSD1306)
      modelCode = 2;
    else if (chosen == OLED_SSD1309)
      modelCode = 3;
    TeenAstroWifi::setHandDisplay(modelCode, submodel, subUsed);
  }
#endif
  SHCrotated = EEPROM.read(EEPROM_DISPLAY180) == 255;
  SHCvisitor = EEPROM.read(EEPROM_VISITOR) == 255;
  if (SHCrotated)
  {
    display->setDisplayRotation(U8G2_R2);
  }

  display->begin();
  maxContrast = EEPROM.read(EEPROM_Contrast);
  if (maxContrast == 0)
    maxContrast = 220;
  display->setContrast(maxContrast);
  buttonPad.setup(pin, active, EEPROM_BSPEED, SHCrotated);
  tickButtons();
#if defined(ARDUINO_LOLIN_S3_MINI) || defined(ARDUINO_ESP32S3_DEV)
  {
    uint8_t storedModel = EEPROM.read(EEPROM_DISPLAYMODEL);
    if (storedModel < 1 || storedModel > oledModelCount)
    {
      buttonPad.setMenuMode();
      uint8_t choice = 0;
      while (choice < 1 || choice > oledModelCount)
        choice = selectOledModel(1);
      EEPROM.write(EEPROM_DISPLAYMODEL, choice);
      EEPROM.commit();
      rebootSHC();
      return;
    }
  }
#endif
  drawIntro();
#ifdef SHC_STARTUP_BUTTON_TEST
  // After Pad/WiFi pin restore — same bias as runtime.
  showStartupButtons(pin, active);
#endif
  displayT1 = EEPROM.read(EEPROM_T1);
  if (displayT1 < 3)
  {
    displayT1 = 3;
    EEPROM.write(EEPROM_T1, displayT1);
    EEPROM.commit();
  }
  displayT2 = EEPROM.read(EEPROM_T2);
  if (displayT2 < displayT1)
  {
    displayT2 = displayT1;
    EEPROM.write(EEPROM_T2, displayT2);
    EEPROM.commit();
  }

#ifdef DEBUG_ON
  DebugSer.begin(9600);
  delay(1000);
#endif
  display->setFont(u8g2_font_helvR12_te);
  int k = 0;
  while (!ta_MountStatus.hasInfoV() && k < 10)
  {
    ta_MountStatus.updateV();
    ta_MountStatus.removeLastConnectionFailure();
    delay(500);
    k++;
  }
  DisplayMessage("SHC " T_VERSION, _version, 1500);
  if (k == 10)
  {
    return;
  } 
  
  DisplayMessage("Main Unit " T_VERSION, ta_MountStatus.getVN(), 1200);
  char line[32] = "";

  char drivername[10] = "";
  ta_MountStatus.getDriverName(drivername);
  strcat(line, ta_MountStatus.getVB());
  strcat(line, " - ");
  strcat(line, drivername);

 
  DisplayMessage("PCB", line, 1200);

  if (ta_MountStatus.checkConnection(SHCFirmwareVersionMajor, SHCFirmwareVersionMinor))
  {    
    if (ta_MountStatus.findFocuser())
    {
      char out[50];
      if (DisplayMessageLX200(m_client->getFocuserVersion(out, sizeof(out))))
      {
        out[31] = 0;
        DisplayMessage("Focuser " T_VERSION, &out[26], 1200);
      }
    }
    ta_MountStatus.updateAllState(true);
    if (!ta_MountStatus.hasGNSSBoard())
    {
      uint8_t lh = 0, lm = 0, ls = 0;
      ta_MountStatus.getLocalTimeCached(lh, lm, ls);
      char date_time[40];
      sprintf(date_time, "%s : %.2d:%.2d:%.2d", T_TIME, lh, lm, ls);
      char date_time2[40];
      sprintf(date_time2, "%s : %s", T_DATE, ta_MountStatus.getUTCdate());
      DisplayMessage(date_time, date_time2, 2000);
    }
    else
    {
      DisplayMessage("GNSS", T_CONNECTED, 1200);
    }
  }
#ifdef RADEC_PAGE
    pages[P_RADEC].show = true;
#endif
#ifdef HA_PAGE
    pages[P_HADEC].show = true;
#endif
#ifdef ALTAZ_PAGE
    pages[P_ALTAZ].show = true;
#endif
#ifdef PUSH_PAGE
    pages[P_PUSH].show = true;
#endif
#ifdef TIME_PAGE
    pages[P_TIME].show = true;
#endif
#ifdef AXIS_STEP_PAGE
    pages[P_AXIS_STEP].show = true;
#endif
#ifdef AXIS_DEG_PAGE
    pages[P_AXIS_DEG].show = true;
#endif
#ifdef FOCUSER_PAGE
    pages[P_FOCUSER].show = true;
#endif
#ifdef ALIGN_PAGE
    pages[P_ALIGN].show = true;
#endif

#ifdef EMU_SHC
  if (buttonPad.isWifiOn() && m_client)
    m_client->enableWifiBridge(true);
#endif

}

void SmartHandController::getNextpage()
{
  for (int k = 1; k < NUMPAGES + 1; k++)
  {
    current_page++;
    if (current_page >= NUMPAGES)
      current_page = 0;
    if (pages[current_page].show)
    {
      if (pages[current_page].p == P_FOCUSER && !ta_MountStatus.hasFocuser())
      {
        pages[current_page].show = false;
        continue;
      }
      break;
    }
  }
}

bool SmartHandController::handleAlignRecenterSpeed()
{
  if (!ta_MountStatus.isAlignRecenter())
    return false;
  if (!(eventbuttons[0] == E_LONGPRESS || eventbuttons[0] == E_LONGPRESSTART))
    return false;

  const bool north = eventbuttons[1] == E_LONGPRESS || eventbuttons[1] == E_CLICK
                  || eventbuttons[1] == E_LONGPRESSTART;
  const bool south = eventbuttons[2] == E_LONGPRESS || eventbuttons[2] == E_CLICK
                  || eventbuttons[2] == E_LONGPRESSTART;
  // Shift alone: N/S stay free for recentering. Shift+N/S match normal night use.
  const bool alone = eventbuttons[1] == E_NONE && eventbuttons[2] == E_NONE
                  && eventbuttons[3] == E_NONE && eventbuttons[4] == E_NONE
                  && eventbuttons[5] == E_NONE && eventbuttons[6] == E_NONE;
#ifdef NO_SPEED_MENU
  if (north) { increaseSpeed(true); time_last_action = millis(); return true; }
  if (south) { increaseSpeed(false); time_last_action = millis(); return true; }
  return false;
#else
  if (!(north || south || alone))
    return false;
  menuSpeedRate();
  time_last_action = millis();
  return true;
#endif
}

void SmartHandController::acceptAlignStar()
{
  TeenAstroMountStatus::AlignReply reply = ta_MountStatus.addStar();
  switch (reply)
  {
  case TeenAstroMountStatus::AlignReply::ALIR_FAILED1:
    DisplayMessage(T_ALIGNMENT, T_FAILED "!", -1);
    break;
  case TeenAstroMountStatus::AlignReply::ALIR_FAILED2:
    DisplayMessage(T_ALIGNMENT, T_WRONG "!", -1);
    break;
  case TeenAstroMountStatus::AlignReply::ALIR_DONE:
    showAlignmentResult();
    break;
  case TeenAstroMountStatus::AlignReply::ALIR_ADDED:
    DisplayMessage(T_STARADDED, "=>", 1000);
    break;
  }
}

void SmartHandController::updateAlign(bool moving)
{
  if (ta_MountStatus.isRemoteAlign())
  {
    if (top - lastpageupdate > 200)
    {
      updateMainDisplay(pages[current_page].p);
    }
    if (moving)
    {
      return;
    }
    if (handleAlignRecenterSpeed())
      return;
    if (eventbuttons[0] == E_CLICK && ta_MountStatus.isAlignRecenter())
      acceptAlignStar();
    return;
  }

  if (ta_MountStatus.isAlignSelect())
  {
    const TeenAstroMountStatus::AlignMode mode = ta_MountStatus.getAlignMode();
    const int star = ta_MountStatus.getAlignStar();
    static int flipShown = 0;
    if (mode != TeenAstroMountStatus::ALIM_SIX || star != 4)
      flipShown = 0;
    if (mode == TeenAstroMountStatus::ALIM_SIX && star == 4 && flipShown != 4)
    {
      buttonPad.setMenuMode();
      const int go = display->UserInterfaceMessage(&buttonPad, T_OTHER_PIER, T_FLIP_THE_MOUNT, T_THEN_3_STARS, T_CANCEL "\n" T_YES);
      buttonPad.setControlerMode();
      flipShown = 4;
      if (go != 2)
      {
        DisplayMessage(T_ALIGNMENT, T_CANCELED, -1);
        m_client->alignAbort();
        ta_MountStatus.stopAlign();
        return;
      }
    }
    char message[24];
    if (mode == TeenAstroMountStatus::ALIM_FOUR)
      snprintf(message, sizeof(message), T_STAR " %d/4", star);
    else if (mode == TeenAstroMountStatus::ALIM_SIX)
      snprintf(message, sizeof(message), T_SIDE " %c %d/3", star <= 3 ? 'A' : 'B', star <= 3 ? star : star - 3);
    else
      snprintf(message, sizeof(message), T_STAR " #%d", star);
    DisplayLongMessage(T_SELECTASTAR, T_FROMFOLLOWINGLIST, "", message, -1);
    if (!SelectStarAlign())
    {
      DisplayMessage(T_SELECTION, T_ABORTED, -1);
      m_client->alignAbort();
      ta_MountStatus.stopAlign();
      m_alignResumeIndex = -1;
      m_alignPicked = 0;
      return;
    }
    else
    {
      ta_MountStatus.nextStepAlign();
    }
  }
  else if (top - lastpageupdate > 200)
  {
    updateMainDisplay(pages[current_page].p);
  }
  if (moving)
  {
    return;
  }
  if (handleAlignRecenterSpeed())
    return;
  if (eventbuttons[0] == E_CLICK && ta_MountStatus.isAlignRecenter())
    acceptAlignStar();
}

void SmartHandController::updatePushing(bool moving)
{
  if (top - lastpageupdate > 200)
  {
    updateMainDisplay(pages[P_PUSH].p);
  }
  if (moving)
  {
    return;
  }
  else if (eventbuttons[0] == E_CLICK)
  {
    buttonPad.setMenuMode();
    if (display->UserInterfaceMessage(&buttonPad, T_SYNCEDAT, T_TARGET, "", T_YES "\n" T_NO) == 1)
    {
      DisplayMessageLX200(m_client->encoderSync(), 0.5);
    }
    buttonPad.setControlerMode();
    DisplayMessageLX200(m_client->encoderStopMotion());
  }
}


void SmartHandController::update()
{
  bool moving = false;
  tickButtons();
  top = millis();
  if (isSleeping())
    return;

  if (!ta_MountStatus.isConnectionValid() && ta_MountStatus.hasInfoV())
  {
    display->sleepOff();
    DisplayMessage("!! " T_ERROR " !!", T_VERSION, 100);
    return;
  }

  if (powerCycleRequired)
  {
    display->sleepOff();
    buttonPad.setMenuMode();
    DisplayMessage(T_PRESS_KEY, T_TO_REBOOT "...", -1);
    DisplayMessage(T_DEVICE, T_WILL_REBOOT "...", 1000);

    rebootSHC();
    return;
  }
#ifdef SHC_DUAL_CORE
  // Alpaca and web traffic run on the other core and can make single :GXAS#
  // reads miss; only a sustained outage means the main unit is gone.
  if (ta_MountStatus.stateFailingFor(SHC_LINK_LOST_MS))
#else
  if (ta_MountStatus.notResponding())
#endif
  {
#if defined(ARDUINO_ARCH_ESP32)
    // ESP32 WiFi serving config pages often causes transient MainUnit UART misses
    // (Wemos usually still answers in time). Do not reboot during/after web I/O.
    if (TeenAstroWifi::webIoGrace())
    {
      ta_MountStatus.removeLastConnectionFailure();
      return;
    }
#endif
    display->sleepOff();
    buttonPad.setMenuMode();
    DisplayMessage("!! " T_ERROR " !!", T_NOT_CONNECTED, -1);
    DisplayMessage(T_DEVICE, T_WILL_REBOOT "...", 1000);

    rebootSHC();
  }

  manualMove(moving);
  if (ta_MountStatus.isAligning())
  {
    updateAlign(moving);
    return;
  }
  if (ta_MountStatus.isPushingto())
  {
    updatePushing(moving);
    return;
  }

  if (top - lastpageupdate > 200)
  {
    updateMainDisplay(pages[current_page].p);
  }

  if (eventbuttons[0] == E_CLICK )
  {
    getNextpage();
    time_last_action = millis();
  }
  else if (moving)
  {
    return;
  }
  else if (eventbuttons[0] == E_LONGPRESS || eventbuttons[0] == E_LONGPRESSTART)
  {
    if (eventbuttons[3] == E_LONGPRESS || eventbuttons[3] == E_CLICK || eventbuttons[3] == E_LONGPRESSTART)
    {
      ta_MountStatus.isPushTo() ? menuTelActionPushTo() :
        ta_MountStatus.encodersEnable() ? menuTelActionPushToGoto() :
        menuTelActionGoto();
    }
    else if (eventbuttons[1] == E_LONGPRESS || eventbuttons[1] == E_CLICK || eventbuttons[1] == E_LONGPRESSTART)
    {
    #ifdef NO_SPEED_MENU
      increaseSpeed(true);
    #else
      menuSpeedRate();
    #endif
    }
    else if (eventbuttons[2] == E_LONGPRESS || eventbuttons[2] == E_CLICK || eventbuttons[2] == E_LONGPRESSTART)
    {
    #ifdef NO_SPEED_MENU
      increaseSpeed(false);
    #else
      menuDisplayActions();
    #endif
    }
    else if (eventbuttons[4] == E_LONGPRESS || eventbuttons[4] == E_CLICK || eventbuttons[4] == E_LONGPRESSTART)
    {
      menuTelSettings();
    }
    else if (eventbuttons[6] == E_LONGPRESS || eventbuttons[6] == E_CLICK || eventbuttons[6] == E_LONGPRESSTART)
    {
      menuFocuserAction();
    }
    else if (eventbuttons[5] == E_LONGPRESS || eventbuttons[5] == E_CLICK || eventbuttons[5] == E_LONGPRESSTART)
    {
      menuFocuserSettings();
    }
    exitMenu = false;
    time_last_action = millis();
  }
 
}

void SmartHandController::tickButtons()
{
  buttonPad.tickButtons();
}

bool SmartHandController::buttonPressed()
{
  return buttonPad.buttonPressed();
}

void SmartHandController::waitForDismiss(int settleMs)
{
  const unsigned long arm = millis() + (unsigned long)(settleMs > 0 ? settleMs : 0);
  for (;;)
  {
    tickButtons();
    delay(50);
    if (settleMs > 0 && (long)(millis() - arm) < 0)
      continue;
    if (!buttonPressed())
      break;
  }
  for (;;)
  {
    tickButtons();
    delay(50);
    if (buttonPressed())
      break;
  }
}

bool SmartHandController::isSleeping()
{
  if (forceDisplayoff)
  {
    if (!buttonPad.shiftPressed())
    {
      bool moving = false;
      manualMove(moving);
      return true;
    }
    else
      forceDisplayoff = false;
  }
  if (buttonPressed())
  {
    time_last_action = millis();
    if (sleepDisplay)
    {
      display->setContrast(maxContrast);
      display->sleepOff();
      sleepDisplay = false;
      lowContrast = false;
      buttonPad.setControlerMode();
      return true;
    }
    if (lowContrast)
    {
      lowContrast = false;
      display->setContrast(maxContrast);
      buttonPad.setControlerMode();
      return true;
    }
  }
  else if (sleepDisplay)
  {
    return true;
  }
  else if ((top - time_last_action) / 10000 > displayT2)
  {
    display->sleepOn();
    sleepDisplay = true;
    buttonPad.setMenuMode();
    return false;
  }
  else if ((top - time_last_action) / 10000 > displayT1 && !lowContrast)
  {
    display->setContrast(0);
    lowContrast = true;
    buttonPad.setMenuMode();
    return true;
  }
  return false;
}

void SmartHandController::manualMove(bool &moving)
{
  if (ta_MountStatus.isPushTo())
    return;
  moving = ta_MountStatus.getTrackingState() == TeenAstroMountStatus::TRK_SLEWING ||
    ta_MountStatus.getParkState() == TeenAstroMountStatus::PRK_PARKING ||
    ta_MountStatus.isSpiralRunning();
  if (moving)
  {
    bool stop = (eventbuttons[0] == E_LONGPRESS || eventbuttons[0] == E_LONGPRESSTART || eventbuttons[0] == E_DOUBLECLICK) ? true : false;
    int it = 1;
    while (!stop && it < 5)
    {
      stop = (eventbuttons[it] == E_LONGPRESS || eventbuttons[it] == E_CLICK || eventbuttons[it] == E_LONGPRESSTART);
      it++;
    }
    if (stop)
    {
      m_client->stopSlew();
      time_last_action = millis();
      display->sleepOff();
      const bool wasAligning = ta_MountStatus.isAligning();
      ta_MountStatus.backStepAlign();
      if (wasAligning && ta_MountStatus.isAlignSelect())
      {
        // Reopen the star list on the star whose goto was broken.
        m_alignResumeIndex = cat_mgr.getIndex();
        dropAlignStar();
      }
      return;
    }
  }
  else
  {
    buttonCommand = false;
    for (int k = 1; k < 7; k++)
    {
      if (Move[k - 1] && (eventbuttons[k] == E_LONGPRESSSTOP || eventbuttons[k] == E_NONE))
      {
        buttonCommand = true;
        Move[k - 1] = false;
        if (k < 5)
        {
          switch (k)
          {
          case 1: m_client->stopMoveNorth(); break;
          case 2: m_client->stopMoveSouth(); break;
          case 3: m_client->stopMoveEast(); break;
          case 4: m_client->stopMoveWest(); break;
          default: break;
          }
        }
        else
        {
          LX200RETURN r = (k == 5) ? m_client->focuserPadStopOut() : m_client->focuserPadStopIn();
          Move[k - 1] = !(r == LX200_VALUESET);
        }
        continue;
      }
      else if (eventbuttons[0] == E_NONE && !Move[k - 1] && (eventbuttons[k] == E_LONGPRESS || eventbuttons[k] == E_CLICK || eventbuttons[k] == E_LONGPRESSTART))
      {
        buttonCommand = true;

        if (k < 5)
        {
          if (!telescoplocked)
          {
            Move[k - 1] = true;
            switch (k)
            {
            case 1: m_client->startMoveNorth(); break;
            case 2: m_client->startMoveSouth(); break;
            case 3: m_client->startMoveEast(); break;
            case 4: m_client->startMoveWest(); break;
            default: break;
            }
          }
        }
        else if (!ta_MountStatus.hasFocuser())
        {
          // No focuser at connection: F+ / F- step the recenter speed.
          // In controller mode a press is LONGPRESSTART (press time is 5 ms).
          if (eventbuttons[k] == E_CLICK || eventbuttons[k] == E_LONGPRESSTART)
            increaseSpeed(k == 5);
        }
        else if (!focuserlocked)
        {
          LX200RETURN r = (k == 5) ? m_client->focuserPadMoveOut() : m_client->focuserPadMoveIn();
          Move[k - 1] = (r == LX200_VALUESET);
        }
        continue;
      }
      moving = moving || Move[k - 1];
    }
    if (buttonCommand)
    {
      time_last_action = millis();
      return;
    }
  }
}
