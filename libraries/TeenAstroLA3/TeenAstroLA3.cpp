// Telescope coordinate conversion
// (C) 2016 Markus L. Noga
// (C) 2019 Charles Lemaire

// Inspired by:
// Toshimi Taki, "A New Concept in Computer-Aided Telescopes", Sky & Telescope Feb 1989, pp. 194-196
// Wikipedia, siderial time article
// Wikipedia, local hour angle article
// Cosine direction vectors

#include "TeenAstroLA3.hpp"
#include <svd3.h>
#include "Arduino.h"

// LA3 methods
//

double LA3::modRad(double angle)
{
	return remainder(angle, 2 * M_PI);
}
// Multiply two 3-vectors
void LA3::crossProduct(double (&out)[3], const double (&a)[3], const double (&b)[3]) {
	out[0]=a[1]*b[2] - a[2]*b[1];
	out[1]=a[2]*b[0] - a[0]*b[2];
	out[2]=a[0]*b[1] - a[1]*b[0];
}

double LA3::dotProduct(const double(&a)[3], const double(&b)[3]) {
	return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

double LA3::angle2Vectors(const double(&a)[3], const double(&b)[3]) {
	double c = dotProduct(a, b) / (norm(a) * norm(b));
	if (c >= 1.0) return 0.0;
	if (c <= -1.0) return M_PI;
	return acos(c);
}

// Calculate the 2-norm of a 3-vector, i.e. its Euclidean length
double LA3::norm(const double (&in)[3]) {
	return sqrt(in[0]*in[0] + in[1]*in[1] + in[2]*in[2]);
}

// Normalize a 3-vector to unit length 
void LA3::normalize(double (&out)[3], const double (&in)[3]) {
	double normInv=1.0/norm(in);
	out[0]=in[0]*normInv;
	out[1]=in[1]*normInv;
	out[2]=in[2]*normInv;
}

// Calculate cosine direction vector from two given polar angles (in radians)
void LA3::toDirCos(double (&dc)[3], double ang1, double ang2) {
	dc[0]= cos(ang2)*cos(-ang1);
	dc[1]= cos(ang2)*sin(-ang1);
	dc[2]= sin(ang2);
}


// Copy a 3x3 matrix 
void LA3::copy(double (&out)[3][3], const double (&in)[3][3]) {
	for(unsigned char i=0; i<3; i++)
		for(unsigned char j=0; j<3; j++)
			out[i][j]=in[i][j];
}

// Transpose a 3x3 matrix 
void LA3::transpose(double (&out)[3][3], const double (&in)[3][3]) {
	for(unsigned char i=0; i<3; i++)
		for(unsigned char j=0; j<3; j++)
			out[i][j]=in[j][i];
}

// Calculate the inverse of a given invertable 3x3 matrix
void LA3::invert(double (&mInv)[3][3], const double (&m)[3][3]) {
	double invDet=1.0/determinant(m);

	mInv[0][0]= (m[1][1]*m[2][2] - m[2][1]*m[1][2]) * invDet;
	mInv[0][1]= (m[0][2]*m[2][1] - m[0][1]*m[2][2]) * invDet;
	mInv[0][2]= (m[0][1]*m[1][2] - m[0][2]*m[1][1]) * invDet;
	mInv[1][0]= (m[1][2]*m[2][0] - m[1][0]*m[2][2]) * invDet;
	mInv[1][1]= (m[0][0]*m[2][2] - m[0][2]*m[2][0]) * invDet;
	mInv[1][2]= (m[1][0]*m[0][2] - m[0][0]*m[1][2]) * invDet;
	mInv[2][0]= (m[1][0]*m[2][1] - m[2][0]*m[1][1]) * invDet;
	mInv[2][1]= (m[2][0]*m[0][1] - m[0][0]*m[2][1]) * invDet;
	mInv[2][2]= (m[0][0]*m[1][1] - m[1][0]*m[0][1]) * invDet;
}

// Calculate determinant of a 3x3 matrix
double LA3::determinant(const double (&m)[3][3]) {
	return m[0][0] * ( m[1][1]*m[2][2] - m[2][1]*m[1][2]) -
	       m[0][1] * ( m[1][0]*m[2][2] - m[1][2]*m[2][0]) +
	       m[0][2] * ( m[1][0]*m[2][1] - m[1][1]*m[2][0]);
}

// Multiply two 3x3 matrices
void LA3::multiply(double (&out)[3][3], const double (&a)[3][3], const double (&b)[3][3]) {
	for(unsigned char i=0; i<3; i++)
		for(unsigned char j=0; j<3; j++) {
			double res=0;
			for(unsigned char k=0; k<3; k++)
				res+=a[i][k] * b[k][j];
			out[i][j]=res;
		}
}

// Multiply 3x3 matrix with 3-vector
void LA3::multiply(double (&out)[3], const double (&m)[3][3], const double (&v)[3]) {
	for(unsigned char i=0; i<3; i++) {
		double res=0;
		for(unsigned char j=0; j<3; j++)
			res+=m[i][j] * v[j];
		out[i]=res;
	}
}

// get getIdentityMatrix
void LA3::getIdentityMatrix(double(&out)[3][3])
{
	out[0][0] = 1;
	out[1][0] = 0;
	out[2][0] = 0;
	//column 1
	out[0][1] = 0;
	out[1][1] = 1;
	out[2][1] = 0;
	//column 2
	out[0][2] = 0;
	out[1][2] = 0;
	out[2][2] = 1;
}

// get a Matrix after a single rotation
void LA3::getSingleRotationMatrix(double(&out)[3][3], const LA3::SingleRotation sr)
{
	double cosA = cos(sr.angle);
	double sinA = sin(sr.angle);
	switch (sr.axis)
	{
	case LA3::ROTAXISX:
	{
		//column 0
		out[0][0] = 1;
		out[1][0] = 0;
		out[2][0] = 0;
		//column 1
		out[0][1] = 0;
		out[1][1] = cosA;
		out[2][1] = sinA;
		//column 2
		out[0][2] = 0;
		out[1][2] = -sinA;
		out[2][2] = cosA;
	}
	break;
	case LA3::ROTAXISY:
	{
		//column 0
		out[0][0] = cosA;
		out[1][0] = 0;
		out[2][0] = -sinA;
		//column 1
		out[0][1] = 0;
		out[1][1] = 1;
		out[2][1] = 0;
		//column 2
		out[0][2] = sinA;
		out[1][2] = 0;
		out[2][2] = cosA;
	}
	break;
	case LA3::ROTAXISZ:
	{
		//column 0
		out[0][0] = cosA;
		out[1][0] = sinA;
		out[2][0] = 0;
		//column 1
		out[0][1] = -sinA;
		out[1][1] = cosA;
		out[2][1] = 0;
		//column 2
		out[0][2] = 0;
		out[1][2] = 0;
		out[2][2] = 1;
	}
	break;
	}
}

// get a Matrix after a sequence of rotations
void LA3::getMultipleRotationMatrix(double(&out)[3][3], const LA3::SingleRotation* sr, int n)
{
	double next_rotm[3][3];
	double curr_rotm[3][3];
	double prod_rotm[3][3];

	getIdentityMatrix(curr_rotm);

	for (int k = 0; k < n; k++)
	{
		getSingleRotationMatrix(next_rotm, sr[k]);
		multiply(prod_rotm, curr_rotm, next_rotm);
		copy(curr_rotm, prod_rotm);
	}
	copy(out, prod_rotm);
}

// Calculate Euler Angle RX0RYRX1 (in radians) from Matrix()
void LA3::getEulerRx0RyRx1(const double(&r)[3][3], double& thetaX0, double& thetaY, double& thetaX1)
{
	if (r[0][0] < 1)
	{
		if (r[0][0] > -1)
		{
			thetaY = acos(r[0][0]);
			thetaX0 = atan2(r[1][0], -r[2][0]);
			thetaX1 = atan2(r[0][1], r[0][2]);
		}
		else // r00 = -1
		{
			// Not a unique solution : thetaX1 - thetaX0 = atan2(-r12 , r11)
			thetaY = M_PI;
			thetaX0 = -atan2(-r[1][2], r[1][1]);
			thetaX1 = 0;
		}
	}
	else // r00 = +1
	{
		// Not a unique solution : thetaX1 + thetaX0 = atan2(-r12 , r11)
		thetaY = 0;
		thetaX0 = atan2(-r[1][2], r[1][1]);
		thetaX1 = 0;
	}
}

// Calculate Euler Angle (in radians) from Matrix()
void LA3::getEulerRzRxRy(const double(&r)[3][3], double& thetaZ, double& thetaX, double& thetaY)
{
  const double cosX = sqrt(r[2][0] * r[2][0] + r[2][2] * r[2][2]);
  if (cosX > 1e-12)
  {
    thetaX = atan2(r[2][1], cosX);
    thetaZ = atan2(-r[0][1], r[1][1]);
    thetaY = atan2(-r[2][0], r[2][2]);
  }
  else if (r[2][1] < 0) // r21 = -1
  {
    // Not a unique solution : thetaY - thetaZ = atan2(r02 , r00 )
    thetaX = -M_PI / 2;
    thetaZ = -atan2(r[0][2], r[0][0]);
    thetaY = 0;
  }
  else // r21 = +1
  {
    // Not a unique solution : thetaY + thetaZ = atan2(r02 , r00 )
    thetaX = +M_PI / 2;
    thetaZ = atan2(r[0][2], r[0][0]);
    thetaY = 0;
  }
}

// Calculate Euler Angle (in radians) from Matrix()
void LA3::getEulerRzRyRx(const double(&r)[3][3], double& thetaZ, double& thetaY, double& thetaX)
{
  const double cosY = sqrt(r[0][0] * r[0][0] + r[1][0] * r[1][0]);
  if (cosY > 1e-12)
  {
    thetaY = atan2(-r[2][0], cosY);
    thetaZ = atan2(r[1][0], r[0][0]);
    thetaX = atan2(r[2][1], r[2][2]);
  }
  else if (r[2][0] < 0) // r20 = -1 => thetaY = +pi/2
  {
    // Not a unique solution : thetaX - thetaZ = atan2(-r12 , r11 )
    thetaY = +M_PI / 2;
    thetaZ = -atan2(r[1][2], r[1][1]);
    thetaX = 0;
  }
  else // r20 = +1 => thetaY = -pi/2
  {
    // Not a unique solution : thetaX + thetaZ = atan2(-r12 , r11 )
    thetaY = -M_PI / 2;
    thetaZ = atan2(-r[1][2], r[1][1]);
    thetaX = 0;
  }
}

void LA3::getEulerRxRyRz(const double(&r)[3][3], double& thetaX, double& thetaY, double& thetaZ)
{
  // atan2 rather than asin: T is only orthonormal to single precision, so a row
  // norm of 1 - 3e-7 would cap asin(r02) about 2.7 arcmin short of +-90 degrees.
  const double cosY = sqrt(r[0][0] * r[0][0] + r[0][1] * r[0][1]);
  if (cosY > 1e-12)
  {
    thetaY = atan2(r[0][2], cosY);
    thetaX = atan2(-r[1][2], r[2][2]);
    thetaZ = atan2(-r[0][1], r[0][0]);
  }
  else if (r[0][2] < 0) // r02 = -1
  {
    // Not a unique solution : thetaZ - thetaX = atan2 ( r10 , r11 )
    thetaY = -M_PI / 2;
    thetaX = 0;
    thetaZ = atan2(r[1][0], r[1][1]);
  }
  else // r02 = +1
  {
    // Not a unique solution : thetaZ + thetaX = atan2 ( r10 , r11 )
    thetaY = +M_PI / 2;
    thetaX = 0;
    thetaZ = atan2(r[1][0], r[1][1]);
  }
}

// -----------------------------------------------------------------------------------------------------------------------------
// Coordinate conversion
// Topocentric <-> Apparent conversions
//
// Forward refraction uses Saemundsson's formula (Meeus, "Astronomical
// Algorithms", Eq. 16.4), the same formula used by Stellarium and matching
// the Nautical Almanac to < 0.07 arcminute.
//
// The inverse starts from Bennett's formula (Meeus Eq. 16.3) and refines with
// Newton-Raphson against Saemundsson so Apparent2Topocentric is the exact
// mathematical inverse of Topocentric2Apparent to double precision. That keeps
// EQ <-> HO round-trips exact and ensures a mount polar-aligned to the
// refracted pole lands on the exact topocentric pole with no special case.
//
// Input/output:  Alt in radians,  Pressure in mbar,  Temperature in °C.

static double saemundssonRefrRad(double h_rad, double TPC)
{
	double h_deg = h_rad * (180.0 / M_PI);
	double arg   = (h_deg + 10.3 / (h_deg + 5.11)) * (M_PI / 180.0);
	return (1.02 / tan(arg) + 0.0019279) * TPC * (M_PI / (180.0 * 60.0));
}

// Saemundsson formula (Meeus Eq. 16.4): true altitude -> apparent altitude
void LA3::Topocentric2Apparent(double& Alt, RefrOpt Opt)
{
	if (!Opt.use || Alt < -0.06) return;  // below ~ -3.5 deg: no correction
	double TPC = (Opt.Pressure / 1010.0) * (283.0 / (273.0 + Opt.Temperature));
	Alt += saemundssonRefrRad(Alt, TPC);
}

// Exact inverse of Topocentric2Apparent: apparent altitude -> true altitude
void LA3::Apparent2Topocentric(double& Alt, RefrOpt Opt)
{
	if (!Opt.use || Alt < -0.06) return;  // below ~ -3.5 deg: no correction
	double target = Alt;
	double TPC    = (Opt.Pressure / 1010.0) * (283.0 / (273.0 + Opt.Temperature));
	// Bennett (Meeus Eq. 16.3) gives an initial guess within ~1-3 arcsec.
	double h0_deg = target * (180.0 / M_PI);
	double R0     = (1.0 / tan((h0_deg + 7.31 / (h0_deg + 4.4)) * (M_PI / 180.0)) + 0.0013515) * TPC;
	double h      = target - R0 * (M_PI / (180.0 * 60.0));
	// Three Newton steps converge quadratically to machine precision (~1e-15 rad).
	for (int i = 0; i < 3; i++)
	{
		double h_deg = h * (180.0 / M_PI);
		double denom = h_deg + 5.11;
		double arg   = (h_deg + 10.3 / denom) * (M_PI / 180.0);
		double s     = sin(arg);
		double f     = h + (1.02 / tan(arg) + 0.0019279) * TPC * (M_PI / (180.0 * 60.0)) - target;
		double df    = 1.0 - (1.02 * TPC * (M_PI / (180.0 * 60.0)) / (s * s)) * (1.0 - 10.3 / (denom * denom));
		if (fabs(df) < 1e-6) break;
		double step  = f / df;
		h -= step;
		if (fabs(step) < 1e-15) break;
	}
	Alt = h;
}


void LA3::printV(const char *label, const double (&v)[3]) {
#ifdef DEBUG_COUT
	char txt[256];
		sprintf(txt, "%s [%f, %f, %f]", label, v[0], v[1], v[2]);
	Serial.println(txt);
#endif
}

void LA3::printV(const char *label, const double (&m)[3][3]) {
#ifdef DEBUG_COUT
	char txt[256];
  sprintf(txt, "%s \t [%f, %f, %f]", label, m[0][0], m[0][1], m[0][2]);
	Serial.println(txt);
	sprintf(txt, "\t [%f, %f, %f]", m[1][0], m[1][1], m[1][2]);
	Serial.println(txt);
	sprintf(txt, "\t [%f, %f, %f]", m[2][0], m[2][1], m[2][2]);
	Serial.println(txt);
#endif
}

void LA3::getsvd(const double(&m)[3][3], double(&u)[3][3], double(&v)[3][3] )
{
	float a11, a12, a13, a21, a22, a23, a31, a32, a33;

	a11 = m[0][0]; a12 = m[0][1]; a13 = m[0][2];
	a21 = m[1][0]; a22 = m[1][1]; a23 = m[1][2];
	a31 = m[2][0]; a32 = m[2][1]; a33 = m[2][2];;

	float   u11, u12, u13,
		u21, u22, u23,
		u31, u32, u33;

	float   s11, s12, s13,
		s21, s22, s23,
		s31, s32, s33;

	float   v11, v12, v13,
		v21, v22, v23,
		v31, v32, v33;

	svd(a11, a12, a13, a21, a22, a23, a31, a32, a33,
		u11, u12, u13, u21, u22, u23, u31, u32, u33,
		s11, s12, s13, s21, s22, s23, s31, s32, s33,
		v11, v12, v13, v21, v22, v23, v31, v32, v33);

	u[0][0] = u11; u[0][1] = u12; u[0][2] = u13;
	u[1][0] = u21; u[1][1] = u22; u[1][2] = u23;
	u[2][0] = u31; u[2][1] = u32; u[2][2] = u33;

	v[0][0] = v11; v[0][1] = v12; v[0][2] = v13;
	v[1][0] = v21; v[1][1] = v22; v[1][2] = v23;
	v[2][0] = v31; v[2][1] = v32; v[2][2] = v33;

}
