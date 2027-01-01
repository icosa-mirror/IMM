// Included by drawingStatic.cpp so every importer target shares the same query implementation.
#include <cmath>
#include <numeric>

namespace ImmImporter
{
namespace Pick
{
    using V = ImmCore::vec3;
    using Box = ImmCore::bound3;
    using Range = DrawingStatic::StrokeRange;
    static V Load(const float *v) { return V(v[0], v[1], v[2]); }
    static V Low(const Box &b) { return V(b.mMinX,b.mMinY,b.mMinZ); }
    static V High(const Box &b) { return V(b.mMaxX,b.mMaxY,b.mMaxZ); }
    static float Coord(V v, int i) { return i == 0 ? v.x : i == 1 ? v.y : v.z; }
    static float Sq(V v) { return dot(v,v); }
    static bool Finite(V v) { return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z); }
    static float Unit(float t) { return t < 0 ? 0 : t > 1 ? 1 : t; }
    static Box Bounds(const Range &r)
    {
        // The stored box includes the nominal radius. A square corner extends
        // to sqrt(2) radii. Packing separates coincident tips by 0.1 mm.
        V lo = Low(r.bounds), hi = High(r.bounds);
        V pad = V(0.00011f) + (hi-lo)*(r.brush == 4 ? 0.208f : 0.0001f);
        return Box(lo-pad,hi+pad);
    }
    static bool Overlap(const Box &a, const Box &b)
    {
        return a.mMinX <= b.mMaxX && a.mMaxX >= b.mMinX && a.mMinY <= b.mMaxY &&
            a.mMaxY >= b.mMinY && a.mMinZ <= b.mMaxZ && a.mMaxZ >= b.mMinZ;
    }
}

void DrawingStatic::StrokeTree::Fit(const std::vector<StrokeRange> &ranges, uint32_t node)
{
    if (node < leaves)
    {
        boxes[node] = include(boxes[node*2], boxes[node*2+1]);
        return;
    }
    const size_t i = node - leaves;
    const size_t begin = i*order.size()/leaves, end = (i+1)*order.size()/leaves;
    auto box = Pick::Bounds(ranges[order[begin]]);
    for (size_t j = begin+1; j < end; ++j) box = include(box, Pick::Bounds(ranges[order[j]]));
    boxes[node] = box;
}

void DrawingStatic::StrokeTree::Build(const std::vector<StrokeRange> &ranges, uint32_t node,
    uint32_t first, uint32_t end)
{
    if (node >= leaves)
    {
        for (uint32_t i = first; i < end; ++i) leafOf[order[i]] = node;
    }
    else
    {
        auto centre = [&](uint32_t i) { return (Pick::Low(ranges[i].bounds)+Pick::High(ranges[i].bounds))*0.5f; };
        bound3 span(1e30f);
        for (uint32_t i=first; i<end; ++i) span = include(span, centre(order[i]));
        const auto size = Pick::High(span)-Pick::Low(span);
        int axis = size.x > size.y ? 0 : 1;
        if (size.z > Pick::Coord(size,axis)) axis = 2;
        // Split at the exact boundary between the two sets of leaves.
        uint32_t left = node*2+1;
        while (left < leaves) left *= 2;
        const uint32_t mid = uint32_t((left-leaves)*order.size()/leaves);
        std::nth_element(order.begin()+first, order.begin()+mid, order.begin()+end,
            [&](uint32_t a, uint32_t b) { return Pick::Coord(centre(a),axis) < Pick::Coord(centre(b),axis); });
        Build(ranges,node*2,first,mid);
        Build(ranges,node*2+1,mid,end);
    }
    Fit(ranges,node);
}

void DrawingStatic::UpdateStrokeTree(const DrawingStatic &next)
{
    auto &tree = mStrokeTree;
    const auto &ranges = next.mStrokeRanges;
    if (!tree.leaves) return;
    if (ranges.size() < tree.order.size()) { tree = {}; return; }
    // Reuse spatial partitions for local changes; leave new tail strokes
    // outside the tree until the next amortized build. No publication allocations.
    for (size_t i = 0; i < tree.order.size(); ++i)
    {
        const auto &a = mStrokeRanges[i], &b = ranges[i];
        if (a.brush == b.brush && !std::memcmp(&a.bounds, &b.bounds, sizeof(bound3))) continue;
        if (++tree.refits > tree.order.size()/4) { tree = {}; return; }
        for (uint32_t node=tree.leafOf[i]; node; node/=2) tree.Fit(ranges,node);
    }
}

namespace Pick
{
    // Decode the same two octahedral axes as the static paint vertex shader.
    static V Axis(uint32_t bits)
    {
        float x = float(bits & 65535)/32767.5f - 1, y = float(bits >> 16)/32767.5f - 1;
        const float z = 1 - fabsf(x) - fabsf(y);
        const float t = z < 0 ? -z : 0;
        return normalize(V(x + (x < 0 ? t : -t), y + (y < 0 ? t : -t), z));
    }
    static float Width(const DrawingStatic::MyVertexFormat &v, float scale)
    {
#if ST_VERTEX_FORMAT == 1
        return float(v.mWidInfo >> 8)*scale;
#else
        return float(v.mWid & 32767)*scale;
#endif
    }

    struct Shape
    {
        V a, b, delta, half, x, y, z, eye;
        float radius;
        bool box;
        Box bounds;
        bool Init(const ImmStrokeQueryV1 &q)
        {
            box = q.shape == IMM_PICK_BOX;
            a = Load(q.from);
            b = q.shape == IMM_PICK_SWEEP ? Load(q.to) : a;
            delta = b-a;
            eye = Load(q.eye);
            radius = q.radius;
            if (q.shape > IMM_PICK_BOX || q.flags & ~7u || !Finite(a) || !Finite(b) || !Finite(delta) ||
                !Finite(eye) || !std::isfinite(radius) || radius < 0) return false;
            V pad(radius);
            if (box)
            {
                half=Load(q.halfSize); x=Load(q.axisX); y=Load(q.axisY); z=cross(x,y);
                if (!Finite(half) || half.x<0 || half.y<0 || half.z<0 || !Finite(x) || !Finite(y) ||
                    fabsf(Sq(x)-1)>0.001f || fabsf(Sq(y)-1)>0.001f || fabsf(dot(x,y))>0.001f) return false;
                pad = abs(x)*half.x + abs(y)*half.y + abs(z)*half.z;
                radius = sqrtf(Sq(half));
            }
            bounds = Box(V(fminf(a.x,b.x),fminf(a.y,b.y),fminf(a.z,b.z))-pad,
                         V(fmaxf(a.x,b.x),fmaxf(a.y,b.y),fmaxf(a.z,b.z))+pad);
            return Finite(Low(bounds)) && Finite(High(bounds));
        }
        V Local(V v) const { v -= a; return V(dot(v,x),dot(v,y),dot(v,z)); }
        bool TriangleBox(V p, V q, V r) const
        {
            p=Local(p); q=Local(q); r=Local(r);
            auto separate = [&](V n) {
                const float projection = dot(abs(n),half);
                const float u=dot(p,n), v=dot(q,n), w=dot(r,n);
                return (u>projection && v>projection && w>projection) ||
                       (u< -projection && v< -projection && w< -projection);
            };
            if (separate(cross(q-p,r-p))) return false;
            for (V axis : {V(1,0,0),V(0,1,0),V(0,0,1)})
                if (separate(axis) || separate(cross(q-p,axis)) || separate(cross(r-q,axis)) ||
                    separate(cross(p-r,axis))) return false;
            return true;
        }
    };

    // Closest point on edge to the query segment, including parallel and point queries.
    static float Edge(const Shape &s, V p, V q, float &t)
    {
        const V e=q-p, d=p-s.a;
        const float a=Sq(e), b=dot(e,s.delta), c=Sq(s.delta), d1=dot(e,d), d2=dot(s.delta,d);
        const float det=a*c-b*b;
        t = det>0 ? Unit((b*d2-c*d1)/det) : 0;
        const float u = c>0 ? Unit((d2+t*b)/c) : 0;
        t = a>0 ? Unit((b*u-d1)/a) : 0;
        return Sq(d+e*t-s.delta*u);
    }

    struct Closest
    {
        float d2, fraction;
        V point;
        bool found = false;
        void Consider(float distance, float t, V position)
        {
            if (distance > d2 || (found && distance == d2)) return;
            found = true; d2 = distance; fraction = t; point = position;
        }
        void Triangle(const Shape &s, V p, V q, V r, float tp, float tq, float tr)
        {
            if (s.box && !s.TriangleBox(p,q,r)) return;
            const V n=cross(q-p,r-p);
            const float nn=Sq(n);
            if (nn>0)
            {
                auto project = [&](V v, bool crossing = false) {
                    const float h=dot(v-p,n)/nn;
                    const V hit=v-n*h;
                    const float b=dot(cross(hit-p,r-p),n)/nn, c=dot(cross(q-p,hit-p),n)/nn;
                    if (b>=0 && c>=0 && b+c<=1)
                        Consider(crossing ? 0.0f : h*h*nn,tp+(tq-tp)*b+(tr-tp)*c,hit);
                };
                project(s.a);
                if (Sq(s.delta)>0)
                {
                    project(s.b);
                    const float slope=dot(s.delta,n);
                    if (slope!=0)
                    {
                        const float u=dot(p-s.a,n)/slope;
                        if (u>=0 && u<=1) project(s.a+s.delta*u,true);
                    }
                }
            }
            auto edge = [&](V a, V b, float ta, float tb) {
                float t;
                float d=Edge(s,a,b,t);
                Consider(d,ta+(tb-ta)*t,a+(b-a)*t);
            };
            edge(p,q,tp,tq); edge(q,r,tq,tr); edge(r,p,tr,tp);
        }
    };

    static void Ring(const DrawingStatic::MyVertexFormat &v, float width, uint32_t brush, V *out)
    {
        const V u=Axis(v.mAxU)*width;
        if (brush==1) { out[0]=v.mPos+u; out[1]=v.mPos-u; return; }
        const V w=Axis(v.mAxV)*(brush==3 ? 0.3f*width : width);
        if (brush==4)
        {
            out[0]=v.mPos-u+w; out[1]=v.mPos-u-w;
            out[2]=v.mPos+u-w; out[3]=v.mPos+u+w;
            return;
        }
        static const float xy[7][2] = {{1,0},{.6234898f,.7818315f},{-.2225209f,.9749279f},
            {-.9009689f,.4338837f},{-.9009689f,-.4338837f},{-.2225209f,-.9749279f},{.6234898f,-.7818315f}};
        for (int i=0;i<7;++i) out[i]=v.mPos+u*xy[i][0]+w*xy[i][1];
    }

    static bool Visible(const DrawingStatic::MyVertexFormat &v, const Shape &shape, bool useEye,
        float drawTime, const DrawingStatic::StrokeGeometry *source, uint32_t i, uint32_t count)
    {
        if (!v.mAlp) return false;
#if ST_VERTEX_FORMAT == 1
        if (drawTime < 0.5f && Element::DrawInTime(i, count) > drawTime) return false;
#else
        if (v.mTim > drawTime) return false;
#endif
        if (!useEye) return true;
        if (source && i<source->mPoints.size())
            return source->mVisibility == Element::VisibilityType::Always ||
                dot(v.mPos-shape.eye,source->mPoints[i].mDir)>0;
#if ST_VERTEX_FORMAT == 0
        if (!(v.mInfo & 128))
        {
            const V dir=V(float(v.mDir[0]),float(v.mDir[1]),float(v.mDir[2]))-V(127.5f);
            return dot(v.mPos-shape.eye,dir)>0;
        }
#endif
        return true;
    }

    static bool Intersect(const Shape &s, const Range &range, const DrawingStatic::MyVertexFormat *v,
        float scale, float drawTime, bool useEye, const DrawingStatic::StrokeGeometry *source, ImmStrokeHitV1 &hit)
    {
        const int sides = range.brush==1 ? 2 : range.brush==4 ? 4 : 7;
        Closest best{ s.radius*s.radius, 0, V(0.0f), false };
        uint32_t segment=0;
        for (uint32_t i=1; i<range.count; ++i)
        {
            const auto &a=v[i-1], &b=v[i];
            float t;
            const float axisDistance=Edge(s,a.mPos,b.mPos,t);
            const float wa=Width(a,scale), wb=Width(b,scale);
            const float limit=(wa>wb ? wa : wb)*(range.brush==4 ? 1.415f : 1.001f)+s.radius;
            if (axisDistance>limit*limit) continue;
            const bool va=Visible(a,s,useEye,drawTime,source,i-1,range.count), vb=Visible(b,s,useEye,drawTime,source,i,range.count);
            if (!va && !vb) continue;
            V p[7], q[7];
            Ring(a,wa,range.brush,p);
            Ring(b,wb,range.brush,q);
            Closest local{ best.d2, 0, V(0.0f), false };
            // Treat a pointer inside a closed cross-section as a zero-distance hit.
            if (sides>2)
            {
                const V axis=a.mPos+(b.mPos-a.mPos)*t;
                const V tip=s.a+s.delta*(Sq(s.delta)>0 ? Unit(dot(axis-s.a,s.delta)/Sq(s.delta)) : 0);
                const V tangent=b.mPos-a.mPos;
                bool inside=Sq(tangent)>0 && fabsf(dot(tip-axis,tangent))<=1.e-6f*sqrtf(Sq(tangent));
                bool pos=false, neg=false;
                for (int j=0;inside && j<sides;++j)
                {
                    int k=(j+1)%sides;
                    V u=p[j]+(q[j]-p[j])*t-tip, w=p[k]+(q[k]-p[k])*t-tip;
                    float side=dot(cross(u,w),tangent);
                    pos |= side>0; neg |= side<0;
                    inside = !(pos && neg);
                }
                if (inside && ((pos || neg) || axisDistance==0)) local.Consider(0,t,tip);
            }
            for (int j=0; j<(sides==2 ? 1 : sides) && (!local.found || local.d2>0); ++j)
            {
                int k=(j+1)%sides;
                local.Triangle(s,p[j],p[k],q[j],0,0,1);
                local.Triangle(s,p[k],q[j],q[k],0,1,1);
            }
            if (!local.found || (!va && local.fraction<=0) || (!vb && local.fraction>=1)) continue;
            if (!best.found || local.d2<best.d2) { best=local; segment=i-1; }
            if (best.d2==0) break;
        }
        if (!best.found) return false;
        hit.segment=segment; hit.fraction=best.fraction; hit.distanceSquared=best.d2;
        hit.position[0]=best.point.x; hit.position[1]=best.point.y; hit.position[2]=best.point.z;
        return true;
    }
}

int DrawingStatic::QueryStrokes(const ImmStrokeQueryV1 &query, float drawTime, int32_t layer, uint64_t handle,
    ImmStrokeHitV1 *hits, uint32_t capacity, ImmStrokeQueryStatsV1 &stats)
{
    Pick::Shape shape;
    if (!shape.Init(query) || (capacity && !hits)) return -2;
    if (!EnsureStrokeRanges()) return -3;
    const auto count = uint32_t(mStrokeRanges.size());
    if (count != mGeometry.mNumStrokes) return -3;
    auto &tree = mStrokeTree;
    const uint32_t oldCount = uint32_t(tree.order.size());
    if (count>32 && (!tree.leaves || (count-oldCount)>32+oldCount/32))
    {
        StrokeTree next;
        next.leaves=1;
        while (next.leaves*8<count) next.leaves*=2;
        next.boxes.resize(next.leaves*2);
        next.order.resize(count);
        next.leafOf.resize(count);
        std::iota(next.order.begin(),next.order.end(),0u);
        next.Build(mStrokeRanges,1,0,count);
        tree=std::move(next);
        stats.built=1;
    }
    stats.indexed=uint32_t(tree.order.size());
    stats.indexBytes=uint32_t(tree.StorageBytes());
    stats.refitLeaves=tree.refits;
    const bool nearest=query.shape==IMM_PICK_NEAREST;
    ImmStrokeHitV1 best{};
    auto test = [&](uint32_t ordinal) {
        const auto &r=mStrokeRanges[ordinal];
        if (r.brush<1 || r.brush>4 || r.count<2 || !Pick::Overlap(shape.bounds,Pick::Bounds(r))) return;
        ++stats.candidates;
        ImmStrokeHitV1 hit{};
        hit.layer=layer; hit.drawing=handle; hit.ordinal=ordinal;
        if (!(query.flags & IMM_PICK_CANDIDATES))
        {
            const auto *source=mSources && ordinal<mSources->size() ? (*mSources)[ordinal].get() : nullptr;
            const auto *points=mGeometry.mBuffers[r.brush].mPoints.GetAddress(r.start);
            if (!Pick::Intersect(shape,r,points,1.7f*mGeometry.mBiggestStroke/32767.f,
                drawTime,(query.flags & IMM_PICK_EYE)!=0,source,hit)) return;
        }
        if (nearest)
        {
            if (!stats.count || hit.distanceSquared<best.distanceSquared ||
                (hit.distanceSquared==best.distanceSquared && ordinal>best.ordinal)) best=hit;
            stats.count=1;
        }
        else
        {
            if (stats.count<capacity) hits[stats.count]=hit;
            ++stats.count;
        }
    };
    if (tree.leaves)
    {
        uint32_t stack[32]={1}, depth=1;
        while (depth)
        {
            const auto node=stack[--depth];
            if (!Pick::Overlap(shape.bounds,tree.boxes[node])) continue;
            if (node<tree.leaves) { stack[depth++]=node*2; stack[depth++]=node*2+1; continue; }
            const size_t i=node-tree.leaves;
            const size_t end=(i+1)*tree.order.size()/tree.leaves;
            for (size_t k=i*tree.order.size()/tree.leaves;k<end;++k) test(tree.order[k]);
        }
    }
    for (uint32_t i=stats.indexed;i<count;++i) test(i);
    if (nearest && stats.count && capacity) *hits=best;
    if (stats.count>1 && stats.count<=capacity)
        std::sort(hits,hits+stats.count,[](const ImmStrokeHitV1 &a,const ImmStrokeHitV1 &b){return a.ordinal<b.ordinal;});
    return 0;
}
}
