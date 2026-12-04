#pragma once
double sin(double); double cos(double); double tan(double); double atan(double); double atan2(double,double);
double exp(double); double log(double); double log10(double); double pow(double,double); double sqrt(double);
double floor(double); double ceil(double); double fabs(double); double ldexp(double,int); double frexp(double,int*);
double rint(double); float floorf(float); float ceilf(float); float sqrtf(float); float fabsf(float);
float sinf(float); float cosf(float); float expf(float); float logf(float); float powf(float,float); float atanf(float);
double hypot(double,double); double modf(double,double*);
#define HUGE_VAL __builtin_huge_val()
double acos(double); double asin(double); double sinh(double); double cosh(double); double tanh(double); double fmod(double,double);
