/**
 * E - Encoder / push-to. One file per letter (plan).
 * All :Ex# sub-commands are TeenAstro specific (not in Meade LX200).
 */
#include "Command.h"
#include "ValueToString.h"

// Write the resolution and direction computed by :EAE#. Calibration only
// updated RAM, so a restart restored the previous EEPROM value — and a result
// above the old 3600 limit was wiped on the next boot.
static void persistCalibratedEncoder(EncoderAxis& enc, int eePulse, int eeReverse)
{
  if (!enc.isPulsePerDegreeFix
      && enc.pulsePerDegree > 0.0
      && enc.pulsePerDegree <= kMaxEncoderPulsePerDegree)
  {
    unsigned long p = (unsigned long)(enc.pulsePerDegree * 100.0 + 0.5);
    if (p > 0 && p <= kMaxEncoderPulsePerDegreeWire)
    {
      XEEPROM.writeLong(getMountAddress(eePulse), (long)p);
      enc.pulsePerDegree = 0.01 * (double)p;
    }
  }
  if (!enc.isReverseFix)
    XEEPROM.write(getMountAddress(eeReverse), enc.reverse ? 1 : 0);
}

// -----------------------------------------------------------------------------
//   E - Encoder / push-to  :EAS# :EAE# :EAQ# :ECT# :ECE# :ECS# :ED# :EMS# :EMU# :EMA# :EMQ#
// -----------------------------------------------------------------------------
void Command_E() {
  switch (commandState.command[1]) {
  case 'A': {
    switch (commandState.command[2]) {
    case 'S': {
      // :EAS#  Align Encoder Start  TeenAstro specific
      double A1, A2, A3;
      mount.motorsEncoders.EncodeSyncMode = ES_OFF;
      mount.syncEwithT();
      mount.getInstrDeg(&A1, &A2, &A3);
      mount.motorsEncoders.encoderA1.setRef(A1);
      mount.motorsEncoders.encoderA2.setRef(A2);
      replyLongTrue();
      break;
    }
    case 'E': {
      // :EAE#  Align Encoder End  TeenAstro specific
      double A1, A2, A3;
      mount.getInstrDeg(&A1, &A2, &A3);
      bool ok1 = mount.motorsEncoders.encoderA1.calibrate(A1);
      bool ok2 = mount.motorsEncoders.encoderA2.calibrate(A2);
      if (ok1)
        persistCalibratedEncoder(mount.motorsEncoders.encoderA1, EE_encoderA1pulsePerDegree, EE_encoderA1reverse);
      if (ok2)
        persistCalibratedEncoder(mount.motorsEncoders.encoderA2, EE_encoderA2pulsePerDegree, EE_encoderA2reverse);
      if ((ok1 || ok2) && !mount.motorsEncoders.enableMotor)
        mount.updateRatios(true, true);
      (ok1 && ok2) ? replyLongTrue() : replyLongFalse();
      break;
    }
    case 'Q':
      // :EAQ#  Align Encoder Quit  TeenAstro specific
      mount.motorsEncoders.encoderA1.delRef();
      mount.motorsEncoders.encoderA2.delRef();
      replyLongTrue();
      break;
    default:
      replyNothing();
      break;
    }
    break;
  }
  case 'C': {
    switch (commandState.command[2]) {
    case 'T':
      // :ECT#  Sync telescope with Encoders  TeenAstro specific
      mount.syncTwithE();
      replyLongTrue();
      break;
    case 'E':
      // :ECE#  Sync Encoders with telescope  TeenAstro specific
      mount.syncEwithT();
      replyLongTrue();
      break;
    case 'S':
      // :ECS#  Sync Telescope and Encoder to Target  TeenAstro specific
      if (rtk.rtcLost())
      {
        replyLongFalse();
        break;
      }
      switch (mount.config.peripherals.PushtoStatus) {
      case PT_RADEC: {
        double newTargetHA = haRange(rtk.LST() * 15.0 - mount.targetCurrent.newTargetRA);
        Coord_EQ EQ_T(0, mount.targetCurrent.newTargetDec * DEG_TO_RAD, newTargetHA * DEG_TO_RAD);
        mount.syncEqu(&EQ_T, mount.getPoleSide(), *localSite.latitude() * DEG_TO_RAD);
        replyLongTrue();
        break;
      }
      case PT_ALTAZ: {
        Coord_HO HO_T(0, mount.targetCurrent.newTargetAlt * DEG_TO_RAD, mount.targetCurrent.newTargetAzm * DEG_TO_RAD, true);
        mount.syncAzAlt(&HO_T, mount.getPoleSide());
        replyLongTrue();
        break;
      }
      default:
        replyLongTrue();
        break;
      }
      break;
    default:
      replyLongUnknow();
      break;
    }
    break;
  }
  case 'D': {
    // :ED#  TeenAstro specific (push-to delta)
    float delta1, delta2;
    int e = 0;
    switch (mount.config.peripherals.PushtoStatus) {
    case PT_RADEC: {
      double newTargetHA = haRange(rtk.LST() * 15.0 - mount.targetCurrent.newTargetRA);
      Coord_EQ EQ_T(0, mount.targetCurrent.newTargetDec * DEG_TO_RAD, newTargetHA * DEG_TO_RAD);
      e = PushToEqu(EQ_T, mount.getPoleSide(), *localSite.latitude() * DEG_TO_RAD, &delta1, &delta2);
      sprintf(commandState.reply, "%d,%+06d,%+06d#", e, (int)(60 * delta1), (int)(60 * delta2));
      break;
    }
    case PT_ALTAZ: {
      Coord_HO HO_T(0, mount.targetCurrent.newTargetAlt * DEG_TO_RAD, mount.targetCurrent.newTargetAzm * DEG_TO_RAD, true);
      e = PushToHor(HO_T, mount.getPoleSide(), &delta1, &delta2);
      sprintf(commandState.reply, "%d,%+06d,%+06d#", e, (int)(60 * delta1), (int)(60 * delta2));
      break;
    }
    default:
      sprintf(commandState.reply, "%d,%+06d,%+06d#", 0, 0, 0);
      break;
    }
    break;
  }
  case 'M': {
    // :EMS# :EMA# :EMU# :EMQ#  TeenAstro specific
    float delta1, delta2;
    int e = 0;
    if (commandState.command[2] == 'S') {
      double newTargetHA = haRange(rtk.LST() * 15.0 - mount.targetCurrent.newTargetRA);
      Coord_EQ EQ_T(0, mount.targetCurrent.newTargetDec * DEG_TO_RAD, newTargetHA * DEG_TO_RAD);
      e = PushToEqu(EQ_T, mount.getPoleSide(), *localSite.latitude() * DEG_TO_RAD, &delta1, &delta2);
      sprintf(commandState.reply, "%d", e);
      mount.config.peripherals.PushtoStatus = PT_RADEC;
    } else if (commandState.command[2] == 'A') {
      Coord_HO HO_T(0, mount.targetCurrent.newTargetAlt * DEG_TO_RAD, mount.targetCurrent.newTargetAzm * DEG_TO_RAD, true);
      e = PushToHor(HO_T, mount.getPoleSide(), &delta1, &delta2);
      sprintf(commandState.reply, "%d", e);
      mount.config.peripherals.PushtoStatus = PT_ALTAZ;
    } else if (commandState.command[2] == 'U') {
      mount.targetCurrent.newTargetRA = (double)XEEPROM.readFloat(getMountAddress(EE_RA));
      mount.targetCurrent.newTargetDec = (double)XEEPROM.readFloat(getMountAddress(EE_DEC));
      double newTargetHA = haRange(rtk.LST() * 15.0 - mount.targetCurrent.newTargetRA);
      Coord_EQ EQ_T(0, mount.targetCurrent.newTargetDec * DEG_TO_RAD, newTargetHA * DEG_TO_RAD);
      e = PushToEqu(EQ_T, mount.getPoleSide(), *localSite.latitude() * DEG_TO_RAD, &delta1, &delta2);
      sprintf(commandState.reply, "%d", e);
      mount.config.peripherals.PushtoStatus = PT_RADEC;
    } else if (commandState.command[2] == 'Q') {
      mount.config.peripherals.PushtoStatus = PT_OFF;
      replyShortTrue();
    } else {
      replyNothing();
    }
    break;
  }
  default:
    replyNothing();
    break;
  }
}
