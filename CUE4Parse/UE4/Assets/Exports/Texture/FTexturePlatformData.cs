using System.Runtime.CompilerServices;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Readers;
using CUE4Parse.UE4.Objects.Core.Math;

namespace CUE4Parse.UE4.Assets.Exports.Texture;

public struct FOptTexturePlatformData
{
    public uint ExtData;
    public uint NumMipsInTail;
}

public struct FSharedImage
{
    public readonly int SizeX;
    public readonly int SizeY;
    public readonly int SizeZ;
    public readonly EPixelFormat Format;
    public readonly byte GammaSpace;
    public readonly FTexture2DMipMap Mip;

    public FSharedImage(FAssetArchive Ar)
    {
        SizeX = Ar.Read<int>();
        SizeY = Ar.Read<int>();
        SizeZ = Ar.Read<int>();
        Format = Ar.Read<EPixelFormat>();
        GammaSpace = Ar.Read<byte>();
        var RawData = Ar.ReadArray<byte>((int)Ar.Read<long>());

        var bulkdata = new FByteArrayData(RawData);
        Mip = new FTexture2DMipMap(bulkdata, SizeX, SizeY, this.SizeZ);
    }
}

public class FTexturePlatformData
{
    private const uint BitMask_CubeMap = 1u << 31;
    private const uint BitMask_HasOptData = 1u << 30;
    private const uint BitMask_HasCpuCopy = 1u << 29;
    private const uint BitMask_NumSlices = BitMask_HasOptData - 1u;

    public readonly int SizeX;
    public readonly int SizeY;
    public readonly uint PackedData; // NumSlices: 1 for simple texture, 6 for cubemap - 6 textures are joined into one
    public bool FF7RPs4Tiled { get; }
    public readonly string PixelFormat;
    public readonly FOptTexturePlatformData OptData;
    public readonly int FirstMipToSerialize;
    public FTexture2DMipMap[] Mips;

    /// <summary>FF7R: number of leading mips stored in the .ubulk (from the extended header).</summary>
    public int FF7RBulkMipCount;
    /// <summary>FF7R: inline blob holding all small mips back to back, starting at its SizeX x SizeY.</summary>
    public FTexture2DMipMap? FF7RPackedMipTail;
    public int FF7RPackedMipTailSlices;
    public int FF7RPackedMipTailCount;
    public readonly FVirtualTextureBuiltData? VTData;
    public readonly FSharedImage? CPUCopy;

    public FTexturePlatformData()
    {
        SizeX = 0;
        SizeY = 0;
        PackedData = 0;
        PixelFormat = string.Empty;
        OptData = default;
        FirstMipToSerialize = -1;
        Mips = [];
        VTData = null;
    }

    public FTexturePlatformData(FAssetArchive Ar, UTexture Owner, bool bSerializeMipData = true)
    {
        const long PlaceholderDerivedDataSize = 16;
        if (Ar.Game >= GAME_UE5_2)
        {
            if (Ar.ReadFlag() && Ar.Game != GAME_InfinityNikki) // bUsingDerivedData
                throw new NotImplementedException("FTexturePlatformData deserialization using derived data is not implemented.");
            Ar.Position += PlaceholderDerivedDataSize - 1;
        }
        else if (Ar is { Game: >= GAME_UE5_0, IsFilterEditorOnly: true } && Ar.Game is not (GAME_UE5_EA_Legacy or GAME_UE5_EA or GAME_TheMatrixAwakens))
        {
            Ar.Position += PlaceholderDerivedDataSize;
        }

        if (Ar.Game == GAME_InfinityNikki) Ar.Position += 4;

        if (Ar.Game == GAME_PlayerUnknownsBattlegrounds)
        {
            SizeX = Ar.Read<short>();
            SizeY = Ar.Read<short>();
            var data = Ar.ReadBytes(3); // int24
            PackedData = (uint) (data[0] + (data[1] << 8) + (data[2] << 16));
        }
        else
        {
            SizeX = Ar.Read<int>();
            SizeY = Ar.Read<int>();
            PackedData = Ar.Read<uint>();
        }

        PixelFormat = Ar.Game == GAME_GearsOfWar4 ? Ar.ReadFName().Text : Ar.ReadFString();

        if (Ar.Game == GAME_DragonQuestXI) Ar.Position += 4;
        // FF7R (UE4.18 fork) sets bit 30 of PackedData to flag a 3-int header here. UE4.18 has no OptData/CPU copy,
        // so those later checks must not fire for FF7R. Layout: unk0, unk1, number of mips stored in the .ubulk.
        FF7RPs4Tiled = Ar.Game == GAME_FinalFantasy7Remake && Ar.Versions.Platform == ETexturePlatform.XboxAndPlaystation4;
        var ff7rExtendedHeader = Ar.Game == GAME_FinalFantasy7Remake && !FF7RPs4Tiled &&
                                 ((PackedData & 0xffff) == 16384 || (PackedData & (1u << 30)) != 0);
        if (ff7rExtendedHeader)
        {
            var unk0 = Ar.Read<int>();
            var unk1 = Ar.Read<int>();
            FF7RBulkMipCount = Ar.Read<int>();
        }

        if (Ar.Game is GAME_DeadIsland2)
        {
            if ((PackedData & (1u << 28)) != 0)
            {
                var scale = Ar.Read<FVector2D>();
            }
            else if (HasCpuCopy())
            {
                FirstMipToSerialize = Ar.Read<int>();
                Mips = Ar.ReadArray(() => new FTexture2DMipMap(Ar, bSerializeMipData));
                var bIsVirtual = Ar.ReadBoolean();
                SizeX = Mips[0].SizeX;
                SizeY = Mips[0].SizeY;
                return;
            }
        }

        if (Ar.Game is GAME_MonsterHunterOutlanders) Ar.Position += 8; // TextureContentHash

        if (HasOptData() && Ar.Game != GAME_FinalFantasy7Remake)
        {
            if (Ar.Game == GAME_MidnightSuns) Ar.Position += 4;
            if (Ar.Game == GAME_Psychonauts2) Ar.Position += 24;
            OptData = Ar.Read<FOptTexturePlatformData>();
        }

        if (HasCpuCopy() && Ar.Game != GAME_FinalFantasy7Remake) // 5.4+
        {
            CPUCopy = new FSharedImage(Ar);
        }

        FirstMipToSerialize = Ar.Read<int>(); // only for cooked, but we don't read FTexturePlatformData for non-cooked textures

        var mipCount = Ar.Read<int>();

        if (Ar.Game == GAME_FinalFantasy7Remake && !FF7RPs4Tiled)
        {
            // Packed mip tail: one inline bulk blob holding every mip from (SizeX x SizeY) down to 1x1, back to back.
            // The matching entries in Mips below are BULKDATA_Unused, so this is the only copy of the small mips.
            FF7RPackedMipTail = new FTexture2DMipMap(Ar, bSerializeMipData);
            FF7RPackedMipTailSlices = Ar.Read<int>();
            FF7RPackedMipTailCount = Ar.Read<int>();
        }

        if (Ar.Game == GAME_DaysGone) Ar.Position += 8;

        Mips = new FTexture2DMipMap[mipCount];
        for (var i = 0; i < Mips.Length; i++)
        {
            Mips[i] = new FTexture2DMipMap(Ar, bSerializeMipData);
        }

        if (Ar.Versions["VirtualTextures"])
        {
            var bIsVirtual = Ar.ReadBoolean();
            if (bIsVirtual)
            {
                VTData = new FVirtualTextureBuiltData(Ar);
            }
        }

        if (Ar.Game is GAME_AssaultFireFuture && Ar.ReadBoolean()) Ar.Position += 112;

        if (Mips.Length > 0)
        {
            SizeX = Mips[0].SizeX;
            SizeY = Mips[0].SizeY;
        }
        else if (VTData != null)
        {
            SizeX = (int) VTData.Width;
            SizeY = (int) VTData.Height;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasCpuCopy() => (PackedData & BitMask_HasCpuCopy) == BitMask_HasCpuCopy;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool HasOptData() => (PackedData & BitMask_HasOptData) == BitMask_HasOptData;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsCubemap() => (PackedData & BitMask_CubeMap) == BitMask_CubeMap;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetNumSlices() => (int) (PackedData & BitMask_NumSlices);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetNumMipsInTail() => (int) OptData.NumMipsInTail;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetExtData() => (int) OptData.ExtData;
}
