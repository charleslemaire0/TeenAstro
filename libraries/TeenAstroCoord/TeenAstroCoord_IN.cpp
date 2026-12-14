#include "TeenAstroCoord_IN.hpp"
#include "TeenAstroCoord_EQ.hpp"
#include "TeenAstroCoord_HO.hpp"
#include <math.h>

namespace {

// Inside this band the mount is on the pole and refraction must not be
// allowed to move the hour angle. Outside it, refraction is left as it is.
const double kPoleInner = 1.0 * M_PI / 180.0;
const double kPoleOuter = 3.0 * M_PI / 180.0;

double distToPole(double dec)
{
  return fabs(M_PI_2 - fabs(dec));
}

double blendAngle(double from, double to, double w)
{
  return LA3::modRad(from + w * LA3::modRad(to - from));
}

// At the pole, Rx and Rz are the same rotation. Refraction shifts the
// reported altitude off the pole, and the extractor then parks the whole
// RA-axis angle in field rotation, so hour angle stays put while the axis
// turns. The unrefracted solution already assigns that angle to hour angle.
// Use it on the pole, and blend back to the refracted solution over the
// next two degrees so a slew through the band does not jump.
Coord_EQ keepPoleHourAngle(Coord_EQ geo, Coord_EQ ref)
{
  const double poleDist = distToPole(geo.Dec());
  if (poleDist >= kPoleOuter)
    return ref;
  if (poleDist <= kPoleInner)
    return geo;
  const double t = (kPoleOuter - poleDist) / (kPoleOuter - kPoleInner);
  const double w = t * t * (3.0 - 2.0 * t);
  return Coord_EQ(blendAngle(ref.FrE(), geo.FrE(), w),
                   (1.0 - w) * ref.Dec() + w * geo.Dec(),
                   blendAngle(ref.Ha(), geo.Ha(), w));
}

}


Coord_IN::Coord_IN(double Axis3, double Axis2, double Axis1) :
  Coord3R(
    { LA3::RotAxis::ROTAXISX, Axis3 },
    { LA3::RotAxis::ROTAXISY, Axis2 },
    { LA3::RotAxis::ROTAXISZ, -Axis1 })
{
};
Coord_HO Coord_IN::To_Coord_HO(const double(&missaligmentinv)[3][3], RefrOpt Opt)
{
  double frh, alt, az_s_direct;
  double tmp1[3][3];
  double tmp2[3][3];
  LA3::SingleRotation rots[3] = {
    m_Eulers[0],
    m_Eulers[1],
    m_Eulers[2]
  };
  LA3::getMultipleRotationMatrix(tmp1, rots, 3);
  LA3::multiply(tmp2, tmp1, missaligmentinv);
  LA3::getEulerRxRyRz(tmp2, frh, alt, az_s_direct);
  if (Opt.use)
  {
    LA3::Apparent2Topocentric(alt, Opt);
  }
  return Coord_HO(frh, alt, modRad(-az_s_direct - M_PI), Opt.use);
};
Coord_EQ Coord_IN::To_Coord_EQ(const double(&missaligmentinv)[3][3], RefrOpt Opt, double Lat)
{
  if (!Opt.use)
    return To_Coord_HO(missaligmentinv, Opt).To_Coord_EQ(Lat);
  LA3::RefrOpt off = Opt;
  off.use = false;
  Coord_EQ geo = To_Coord_HO(missaligmentinv, off).To_Coord_EQ(Lat);
  if (distToPole(geo.Dec()) <= kPoleInner)
    return geo;
  return keepPoleHourAngle(geo, To_Coord_HO(missaligmentinv, Opt).To_Coord_EQ(Lat));
};
Coord_HO Coord_IN::To_Coord_HO(const double(&missaligmentinv)[3][3], RefrOpt Opt, const HeadModel &head)
{
  if (head.isZero())
    return To_Coord_HO(missaligmentinv, Opt);

  double frh, alt, az_s_direct;
  double tmp1[3][3];
  double tmp2[3][3];
  LA3::SingleRotation rots[HEADMODEL_CHAIN_LEN];
  HeadGeom::chain(rots, m_Eulers[0].angle, m_Eulers[1].angle, m_Eulers[2].angle, head);
  LA3::getMultipleRotationMatrix(tmp1, rots, HEADMODEL_CHAIN_LEN);
  LA3::multiply(tmp2, tmp1, missaligmentinv);
  LA3::getEulerRxRyRz(tmp2, frh, alt, az_s_direct);
  if (Opt.use)
  {
    LA3::Apparent2Topocentric(alt, Opt);
  }
  return Coord_HO(frh, alt, modRad(-az_s_direct - M_PI), Opt.use);
};
Coord_EQ Coord_IN::To_Coord_EQ(const double(&missaligmentinv)[3][3], RefrOpt Opt, double Lat, const HeadModel &head)
{
  if (!Opt.use)
    return To_Coord_HO(missaligmentinv, Opt, head).To_Coord_EQ(Lat);
  LA3::RefrOpt off = Opt;
  off.use = false;
  Coord_EQ geo = To_Coord_HO(missaligmentinv, off, head).To_Coord_EQ(Lat);
  if (distToPole(geo.Dec()) <= kPoleInner)
    return geo;
  return keepPoleHourAngle(geo, To_Coord_HO(missaligmentinv, Opt, head).To_Coord_EQ(Lat));
};
double Coord_IN::Axis3()
{
  return m_Eulers[0].angle;
};
double Coord_IN::Axis2()
{
  return m_Eulers[1].angle;
};
double Coord_IN::Axis1()
{
  return -m_Eulers[2].angle;
};
double Coord_IN::Axis1_direct()
{
  return m_Eulers[2].angle;
};
