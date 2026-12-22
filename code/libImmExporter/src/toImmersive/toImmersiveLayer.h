#pragma once

#include "libImmCore/src/libBasics/piStreamO.h"
#include "libImmCore/src/libBasics/piArray.h"
#include "../document/layer.h"
#include "libImmCore/src/modelBindings.h"

namespace ImmExporter
{

	namespace tiLayer
	{
		struct DelayedSerialization
		{
			Layer*   mLayer;
			uint32_t mFileLayer;
			uint64_t mTableOffset;
		};

        const char *LayerTypeName(Layer::Type type);
		bool ExportLayer(ImmCore::piOStream *fp, Layer* la, ImmCore::piArray *delayed, uint32_t fps, ImmCore::ModelBindings &models);
	}

}
