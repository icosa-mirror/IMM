#pragma once

#include "libImmCore/src/libBasics/piVecTypes.h"

using namespace ImmCore;

namespace ImmImporter
{

typedef struct
{
    vec3  mPos;  // (stored) position
    vec3  mNor;  // (stored) geometry orientation
    vec3  mDir;  // (stored) view direction at drawing time
    vec3  mCol;  // (stored) color
    int   mTra;  // (stored) transparency                       8 bits
    int   mWid;  // (stored) width:                            15 bits:  float mWidFloat =  (1.7f*biggestStroke)*piQuantize::ibits15(mWid) = (1.7f*biggestStroke)*float(mWid)/32767.0f;
    float mLen;  // (computed) arclength
    float mTim;  // (computed) time

} Point;

class Element
{
public:
	enum class BrushSectionType : uint32_t
	{
		Point = 0,
		Segment = 1,
		Circle = 2,
		Ellipse = 3,
		Square = 4,
		Count = 5
	};

	enum class VisibilityType : uint32_t
	{
		FadePow2 = 0,
		Always = 1
		// FadePow1
		// FadePow4
		// FadePow8
	};

	// Float point data as an editor holds it. Both the live-edit ABI and the viewer's test
	// harness build elements from this, so geometry created either way is identical.
	struct PointSource
	{
		vec3  mPos;
		vec3  mNor;
		vec3  mDir;
		vec3  mCol;    // 0..1
		float mAlpha;  // 0..1
		float mWidth;  // world units, quantised against biggestStroke
		float mLength;
		float mTime;
	};

	static const int kSectionsLUT[];
	static const int kMaxPoints = 8192;

public:
    Element();
    ~Element();

	void Make(int num, BrushSectionType bid, VisibilityType mode);

	// Make() plus point transfer and Compute(), i.e. everything needed to hand the element to
	// a drawing. Widths and alpha are quantised exactly as the exporter quantises them before
	// writing a file, so a live element and an exported one describe the same pixels.
	bool Set(const PointSource * points, int numPoints, BrushSectionType bid, VisibilityType mode, float biggestStroke);


    void Compute(float biggestStroke);
    vec3 ComputeTangent(int i) const;
    void ComputeBasis(int i, vec3 * tan, vec3 *u, vec3 * v) const;


    // Draw In is normalized independently for each stroke. The last point is below 0.5.
    static float DrawInTime(uint32_t index, uint32_t count)
    {
        return 0.5f * (static_cast<float>(index) / static_cast<float>(count));
    }
	inline const uint32_t GetNumPoints(void) const { return mNumPoints; }
	inline Point* GetPoints(void) { return mPoints; }
           float GetWidth(int vertex, float biggestStroke) const;
	inline const bound3   GetBBox(void) const { return mBBox; }
	inline const BrushSectionType GetBrush(void) const { return mBrush; }
	inline const VisibilityType GetVisibleMode(void) const { return mVisibleMode; }
	const int GetNumPolygons() const;
    static uint32_t PolygonCount(BrushSectionType brush, uint32_t count);

private:
    // geometry
	Point mPoints[8192];
	uint32_t mNumPoints;
	VisibilityType mVisibleMode;
	BrushSectionType mBrush;
    bound3 mBBox;
    float mLength;
};

}
