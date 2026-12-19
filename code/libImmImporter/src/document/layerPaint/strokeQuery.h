#pragma once
#include <stdint.h>

// All coordinates and distances are in drawing space. The caller owns all buffers.
enum ImmStrokeShapeV1
{
    IMM_PICK_NEAREST = 0, IMM_PICK_SPHERE = 1, IMM_PICK_SWEEP = 2, IMM_PICK_BOX = 3
};
enum ImmStrokeFlagsV1
{
    IMM_PICK_CURRENT = 1, // require the visible, currently exposed drawing
    IMM_PICK_EYE = 2,     // test view-dependent fade with eye in drawing space
    IMM_PICK_CANDIDATES = 4 // conservative bounds only, including transparent points
};
typedef struct ImmStrokeQueryV1
{
    uint32_t shape, flags;
    float from[3], radius, to[3], eye[3];
    float halfSize[3], axisX[3], axisY[3]; // box centre = from, Z = X cross Y
} ImmStrokeQueryV1;

typedef struct ImmStrokeHitV1
{
    uint64_t drawing;
    uint32_t ordinal, segment;
    float fraction, distanceSquared, position[3];
    int32_t layer;
} ImmStrokeHitV1;

typedef struct ImmStrokeQueryStatsV1
{
    uint32_t count, candidates, indexed, indexBytes;
    uint32_t built, refitLeaves;
} ImmStrokeQueryStatsV1;
