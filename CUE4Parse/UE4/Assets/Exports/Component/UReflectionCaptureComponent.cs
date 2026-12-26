using CUE4Parse.Compression;
using CUE4Parse.UE4.Assets.Exports.BuildData;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;

namespace CUE4Parse.UE4.Assets.Exports.Component;

public class UReflectionCaptureComponent : USceneComponent
{
    public bool bLegacy = false;
    public FGuid? SavedVersion;
    public float AverageBrightness = 1.0f;
    public FReflectionCaptureMapBuildData? LegacyMapBuildData;

    /// <summary>FF7R: log2 scale of the encoded data (0 to ~10): radiance = texel x 2^value, so bright captures fit BC6H.</summary>
    public float FF7RLog2Scale;
    public bool FF7RPs4Tiled;
    /// <summary>FF7R: BC6H cubemap payload stored as a 2D image (see <see cref="FF7RRowPitch"/>).</summary>
    public byte[]? FF7REncodedData;
    public int FF7RCubemapSize;
    /// <summary>FF7R: bytes per row of 4x4 blocks. Each mip holds the 6 faces stacked vertically; rows narrower than
    /// the pitch are zero-padded.</summary>
    public int FF7RRowPitch;

    override public void Deserialize(FAssetArchive Ar, long validPos)
    {
        base.Deserialize(Ar, validPos);

        if (Ar.Game == EGame.GAME_FinalFantasy7Remake)
        {
            // bLegacy, AverageBrightness, log2 scale, formats { FName, bHasData, CubemapSize, RowPitch, byte[] }.
            bLegacy = Ar.ReadBoolean();
            if (!bLegacy) return;
            AverageBrightness = Ar.Read<float>();
            FF7RPs4Tiled = Ar.Versions.Platform == Texture.ETexturePlatform.XboxAndPlaystation4;
            if (!FF7RPs4Tiled) FF7RLog2Scale = Ar.Read<float>();
            var count = Ar.Read<int>();
            for (var i = 0; i < count; i++)
            {
                Ar.ReadFName();
                if (!Ar.ReadBoolean()) continue;
                var size = Ar.Read<int>();
                var pitch = Ar.Read<int>();
                var data = Ar.ReadArray<byte>();
                if (FF7REncodedData != null) continue;
                FF7RCubemapSize = size;
                FF7RRowPitch = FF7RPs4Tiled ? 0 : pitch; // console metadata is not a linear pitch
                FF7REncodedData = data;
            }
            return;
        }

        if (FReflectionCaptureObjectVersion.Get(Ar) < FReflectionCaptureObjectVersion.Type.MoveReflectionCaptureDataToMapBuildData)
        {
            if (Ar.Ver >= EUnrealEngineObjectUE4Version.REFLECTION_CAPTURE_COOKING)
                bLegacy = Ar.ReadBoolean();

            if (Ar.Ver >= EUnrealEngineObjectUE4Version.REFLECTION_DATA_IN_PACKAGES)
            {
                if (Ar.Game >= GAME_UE4_19)
                {
                    SavedVersion = Ar.Read<FGuid>();
                    if (FRenderingObjectVersion.Get(Ar) >= FRenderingObjectVersion.Type.ReflectionCapturesStoreAverageBrightness)
                        AverageBrightness = Ar.Read<float>();

                    var EndOffset = Ar.Read<int>();
                    FGuid LegacyReflectionCaptureVer = new(0x0c669396, 0x9cb849ae, 0x9f4120ff, 0x5812f4d3);
                    if (SavedVersion != LegacyReflectionCaptureVer)
                    {
                        Ar.Position = EndOffset;
                    }
                    else
                    {
                        if (!Ar.ReadBoolean())  return;

                        LegacyMapBuildData = new FReflectionCaptureMapBuildData();
                        if (FRenderingObjectVersion.Get(Ar) >= FRenderingObjectVersion.Type.CustomReflectionCaptureResolutionSupport)
                        {
                            LegacyMapBuildData.CubemapSize = Ar.Read<int>();
                        }
                        else
                        {
                            LegacyMapBuildData.CubemapSize = 128;
                            var CompressedCapturedData = Ar.ReadArray<byte>();
                            if (CompressedCapturedData.Length <= 0) return;
                            var byteAr = new FByteArchive("CompressedCapturedData", CompressedCapturedData, Ar.Versions);
                            var uncompressedSize = byteAr.Read<int>();
                            var compressedSize = byteAr.Read<int>();

                            LegacyMapBuildData.FullHDRCapturedData = Compression.Compression.Decompress(byteAr.ReadArray<byte>(compressedSize), uncompressedSize, CompressionMethod.Zlib);
                        }

                        LegacyMapBuildData.AverageBrightness = AverageBrightness;
                    }
                }
                else
                {
                    if (bLegacy)
                    {
                        if (Ar.Game >= GAME_UE4_14)
                            AverageBrightness = Ar.Read<float>();
                        var formatsCount = Ar.Read<int>();
                        for (var i = 0; i < formatsCount; i++)
                        {
                            var format = Ar.ReadFName();
                            if (format.Text == "FullHDR")
                            {
                                if (Ar.ReadBoolean())
                                {
                                    LegacyMapBuildData = new FReflectionCaptureMapBuildData();
                                    LegacyMapBuildData.CubemapSize = Ar.Read<int>();
                                    if (Ar.Game == GAME_TheVanishingofEthanCarter) Ar.Position += 4;
                                    LegacyMapBuildData.FullHDRCapturedData = Ar.ReadArray<byte>();
                                }
                            }
                            else if (Ar.ReadBoolean())
                                Ar.SkipFixedArray(1); // EncodedHDRData
                        }
                    }
                }
            }
        }
    }

    protected internal override void WriteJson(JsonWriter writer, JsonSerializer serializer)
    {
        base.WriteJson(writer, serializer);
        writer.WritePropertyName(nameof(bLegacy));
        writer.WriteValue(bLegacy);
        writer.WritePropertyName(nameof(SavedVersion));
        serializer.Serialize(writer, SavedVersion);
        writer.WritePropertyName(nameof(AverageBrightness));
        writer.WriteValue(AverageBrightness);
        if (FF7REncodedData is not null)
        {
            writer.WritePropertyName(nameof(FF7RLog2Scale));
            writer.WriteValue(FF7RLog2Scale);
            writer.WritePropertyName(nameof(FF7RCubemapSize));
            writer.WriteValue(FF7RCubemapSize);
            writer.WritePropertyName(nameof(FF7RRowPitch));
            writer.WriteValue(FF7RRowPitch);
            writer.WritePropertyName("FF7REncodedDataLength");
            writer.WriteValue(FF7REncodedData.Length);
        }
        if (LegacyMapBuildData is not null)
        {
            writer.WritePropertyName(nameof(LegacyMapBuildData));
            serializer.Serialize(writer, LegacyMapBuildData);
        }
    }
}
