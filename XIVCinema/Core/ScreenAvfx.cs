// SPDX-License-Identifier: GPL-3.0-only
// Adapted 2026-12-30 for XIVCinema (single textured, depth-tested screen).
// Source: https://github.com/SAD777A/PrismStage/blob/ef8797ad3e8127931c44056158826d95076924ec/src/PrismStage.Core/StudioAvfxBuilder.cs
using System;
using System.IO;
using System.Numerics;
using System.Text;

namespace XIVCinema.Core;

/// <summary>Emitter + LightModel mesh. No soft fade, camera alignment or billboard.</summary>
internal static class ScreenAvfx
{
    public const int AvfxFormatVersion = 0x20110913;
    public const int TriggerSlotCount = 12;
    public const int VertexByteStride = 36;
    private const int ParticleVarietyLightModel = 13;
    private const int TextureFilterEnable = 1, TextureBorderClamp = 1, TextureCalcMultiply = 0;

    public static byte[] Build(string textureVirtualPath, bool flipHorizontal = false)
    {
        if (!textureVirtualPath.StartsWith("vfx/xivcinema/", StringComparison.Ordinal) ||
            !textureVirtualPath.EndsWith(".atex", StringComparison.Ordinal) || textureVirtualPath.Length > 80 ||
            textureVirtualPath.Contains("..", StringComparison.Ordinal) || textureVirtualPath.Contains('\0'))
            throw new ArgumentException("Invalid cinema material path.");
        var mesh = ScreenMesh.Build(flipHorizontal);
        return AvfxBinaryWriter.Encode(root => AvfxBinaryWriter.WriteNested(root, "AVFX", body =>
        {
            WriteHeader(body, mesh);
            WriteScheduler(body);
            WriteTimeline(body);
            WriteEmitter(body);
            WriteParticle(body);
            WriteTexture(body, textureVirtualPath);
            WriteModel(body, mesh);
        }));
    }

    private static void WriteHeader(BinaryWriter w, ScreenMesh mesh)
    {
        AvfxBinaryWriter.WriteInt(w, "Ver", AvfxFormatVersion);
        AvfxBinaryWriter.WriteInt(w, "bDFP", 1);
        AvfxBinaryWriter.WriteInt(w, "bFG", 0);
        AvfxBinaryWriter.WriteInt(w, "bTS", 0);
        AvfxBinaryWriter.WriteInt(w, "bASH", 0);
        AvfxBinaryWriter.WriteInt(w, "bCBC", 1);
        AvfxBinaryWriter.WriteInt(w, "bCul", 1);

        AvfxBinaryWriter.WriteFloat(w, "CBPx", mesh.ClipBoxCenter.X);
        AvfxBinaryWriter.WriteFloat(w, "CBPy", mesh.ClipBoxCenter.Y);
        AvfxBinaryWriter.WriteFloat(w, "CBPz", mesh.ClipBoxCenter.Z);
        AvfxBinaryWriter.WriteFloat(w, "CBSx", mesh.ClipBoxExtent.X);
        AvfxBinaryWriter.WriteFloat(w, "CBSy", mesh.ClipBoxExtent.Y);
        AvfxBinaryWriter.WriteFloat(w, "CBSz", mesh.ClipBoxExtent.Z);

        AvfxBinaryWriter.WriteFloat(w, "ZBMs", 1f);
        AvfxBinaryWriter.WriteFloat(w, "ZBMd", 0f);
        AvfxBinaryWriter.WriteInt(w, "bCmS", 0);
        AvfxBinaryWriter.WriteInt(w, "bFEL", 0);
        AvfxBinaryWriter.WriteInt(w, "bOSt", 0);
        AvfxBinaryWriter.WriteFloat(w, "SPFR", 0.15f);
        AvfxBinaryWriter.WriteFloat(w, "SKO", -8f);

        AvfxBinaryWriter.WriteInt(w, "DwLy", 3 /* BaseLower: opaque scene already populated Z */);
        AvfxBinaryWriter.WriteInt(w, "DwOT", 0);
        AvfxBinaryWriter.WriteFloat(w, "DLST", 0f);
        AvfxBinaryWriter.WriteFloat(w, "PL1S", 0f);
        AvfxBinaryWriter.WriteFloat(w, "PL2S", 0f);

        // Identity revised values
        AvfxBinaryWriter.WriteFloat(w, "RvPx", 0f);
        AvfxBinaryWriter.WriteFloat(w, "RvPy", 0f);
        AvfxBinaryWriter.WriteFloat(w, "RvPz", 0f);
        AvfxBinaryWriter.WriteFloat(w, "RvRx", 0f);
        AvfxBinaryWriter.WriteFloat(w, "RvRy", 0f);
        AvfxBinaryWriter.WriteFloat(w, "RvRz", 0f);
        AvfxBinaryWriter.WriteFloat(w, "RvSx", 1f);
        AvfxBinaryWriter.WriteFloat(w, "RvSy", 1f);
        AvfxBinaryWriter.WriteFloat(w, "RvSz", 1f);
        AvfxBinaryWriter.WriteFloat(w, "RvR", 1f);
        AvfxBinaryWriter.WriteFloat(w, "RvG", 1f);
        AvfxBinaryWriter.WriteFloat(w, "RvB", 1f);

        // Angle fade disabled
        AvfxBinaryWriter.WriteInt(w, "AFXe", 0);
        AvfxBinaryWriter.WriteFloat(w, "AFXi", MathF.PI);
        AvfxBinaryWriter.WriteFloat(w, "AFXo", MathF.PI);
        AvfxBinaryWriter.WriteInt(w, "AFYe", 0);
        AvfxBinaryWriter.WriteFloat(w, "AFYi", MathF.PI);
        AvfxBinaryWriter.WriteFloat(w, "AFYo", MathF.PI);
        AvfxBinaryWriter.WriteInt(w, "AFZe", 0);
        AvfxBinaryWriter.WriteFloat(w, "AFZi", MathF.PI);
        AvfxBinaryWriter.WriteFloat(w, "AFZo", MathF.PI);
        AvfxBinaryWriter.WriteInt(w, "bGFE", 0);
        AvfxBinaryWriter.WriteFloat(w, "GFIM", 1f);

        // Node counts: 1 Scheduler, 1 Timeline, 1 Emitter, 1 Particle, 1 Texture, 1 Model
        AvfxBinaryWriter.WriteInt(w, "ScCn", 1);
        AvfxBinaryWriter.WriteInt(w, "TlCn", 1);
        AvfxBinaryWriter.WriteInt(w, "EmCn", 1);
        AvfxBinaryWriter.WriteInt(w, "PrCn", 1);
        AvfxBinaryWriter.WriteInt(w, "EfCn", 0);
        AvfxBinaryWriter.WriteInt(w, "BdCn", 0);
        AvfxBinaryWriter.WriteInt(w, "TxCn", 1);
        AvfxBinaryWriter.WriteInt(w, "MdCn", 1);
    }

    private static void WriteScheduler(BinaryWriter w)
    {
        byte[] activeEntry = AvfxBinaryWriter.Encode(e =>
        {
            AvfxBinaryWriter.WriteInt(e, "bEna", 1);
            AvfxBinaryWriter.WriteInt(e, "StTm", 0);
            AvfxBinaryWriter.WriteInt(e, "TlNo", 0);
        });
        byte[] inactiveEntry = AvfxBinaryWriter.Encode(e =>
        {
            AvfxBinaryWriter.WriteInt(e, "bEna", 1);
            AvfxBinaryWriter.WriteInt(e, "StTm", 0);
            AvfxBinaryWriter.WriteInt(e, "TlNo", -1);
        });

        AvfxBinaryWriter.WriteNested(w, "Schd", s =>
        {
            AvfxBinaryWriter.WriteInt(s, "ItCn", 1);
            AvfxBinaryWriter.WriteInt(s, "TrCn", TriggerSlotCount);
            AvfxBinaryWriter.WriteChunk(s, "Item", activeEntry);

            for (int slot = 1; slot <= TriggerSlotCount; slot++)
            {
                int currentSlot = slot;
                AvfxBinaryWriter.WriteNested(s, "Trgr", tr =>
                {
                    tr.Write(activeEntry);
                    for (int i = 0; i < currentSlot; i++)
                        tr.Write(inactiveEntry);
                });
            }
        });
    }

    private static void WriteTimeline(BinaryWriter w)
    {
        AvfxBinaryWriter.WriteNested(w, "TmLn", tl =>
        {
            AvfxBinaryWriter.WriteInt(tl, "LpSt", 0);
            AvfxBinaryWriter.WriteInt(tl, "LpEd", 0);
            AvfxBinaryWriter.WriteInt(tl, "BnNo", -1);
            AvfxBinaryWriter.WriteInt(tl, "TICn", 1);
            AvfxBinaryWriter.WriteInt(tl, "CpCn", 0);
            AvfxBinaryWriter.WriteNested(tl, "Item", item =>
            {
                AvfxBinaryWriter.WriteInt(item, "bEna", 1);
                AvfxBinaryWriter.WriteInt(item, "StTm", 0);
                AvfxBinaryWriter.WriteInt(item, "EdTm", -1);
                AvfxBinaryWriter.WriteInt(item, "BdNo", -1);
                AvfxBinaryWriter.WriteInt(item, "EfNo", -1);
                AvfxBinaryWriter.WriteInt(item, "EmNo", 0);
                AvfxBinaryWriter.WriteInt(item, "Plfm", 0);
            });
        });
    }

    private static void WriteEmitter(BinaryWriter w)
    {
        AvfxBinaryWriter.WriteNested(w, "Emit", em =>
        {
            AvfxBinaryWriter.WriteInt(em, "SdNo", -1);
            AvfxBinaryWriter.WriteInt(em, "LpSt", 0);
            AvfxBinaryWriter.WriteInt(em, "LpEd", 0);
            AvfxBinaryWriter.WriteInt(em, "ClCn", 30);
            AvfxBinaryWriter.WriteInt(em, "EfNo", -1);
            AvfxBinaryWriter.WriteChunk(em, "bAD", [0]);
            AvfxBinaryWriter.WriteInt(em, "EVT", 0);
            AvfxBinaryWriter.WriteInt(em, "RBDT", 2);
            AvfxBinaryWriter.WriteInt(em, "CCOT", 0);
            AvfxBinaryWriter.WriteInt(em, "ROT", 2);
            AvfxBinaryWriter.WriteInt(em, "PrCn", 1);
            AvfxBinaryWriter.WriteInt(em, "EmCn", 0);

            WriteInfiniteLife(em);
            WriteScalarCurve(em, "CrC", 1f);
            WriteScalarCurve(em, "CrI", 100f);
            WriteScalarCurve(em, "ARs", 1f);
            WriteWhiteColor(em);
            WriteIdentityAxis(em, "Pos");
            WriteIdentityAxis(em, "Rot");
            WriteIdentityAxis(em, "Scl");

            // Initial particle: emits at frame 0 (GPose paused compatible) and inherits emitter transform.
            AvfxBinaryWriter.WriteNested(em, "ItPr", it =>
            {
                AvfxBinaryWriter.WriteInt(it, "bEnb", 1);
                AvfxBinaryWriter.WriteInt(it, "TgtB", 0);
                AvfxBinaryWriter.WriteInt(it, "LoDr", 0);
                AvfxBinaryWriter.WriteInt(it, "CrTm", 0);
                AvfxBinaryWriter.WriteInt(it, "CrCn", 1);
                AvfxBinaryWriter.WriteInt(it, "CrPr", 100);
                AvfxBinaryWriter.WriteInt(it, "PICd", 2);
                AvfxBinaryWriter.WriteInt(it, "PICo", 0);
                AvfxBinaryWriter.WriteInt(it, "ICbS", 1);
                AvfxBinaryWriter.WriteInt(it, "ICbR", 1);
                AvfxBinaryWriter.WriteInt(it, "ICbP", 1);
                AvfxBinaryWriter.WriteInt(it, "ICbB", 0);
                AvfxBinaryWriter.WriteInt(it, "ICSK", 0);
                AvfxBinaryWriter.WriteInt(it, "IPbV", 0);
                AvfxBinaryWriter.WriteInt(it, "IPbL", 0);
                AvfxBinaryWriter.WriteInt(it, "bOvr", 0);
                AvfxBinaryWriter.WriteInt(it, "OvrV", 60);
                AvfxBinaryWriter.WriteInt(it, "OvrR", 0);
                AvfxBinaryWriter.WriteInt(it, "PrLk", -1);
                AvfxBinaryWriter.WriteInt(it, "StFr", 0);
                AvfxBinaryWriter.WriteInt(it, "bStN", 0);
                AvfxBinaryWriter.WriteFloat(it, "BIAX", 0f);
                AvfxBinaryWriter.WriteFloat(it, "BIAY", 0f);
                AvfxBinaryWriter.WriteFloat(it, "BIAZ", 0f);
                AvfxBinaryWriter.WriteFloat(it, "GenD", 0f);
                AvfxBinaryWriter.WriteInt(it, "bGD", 0);
            });
        });
    }

    private static void WriteParticle(BinaryWriter w)
    {
        const int envRate = 0, dirRate = 0, cullingMode = 0;
        AvfxBinaryWriter.WriteNested(w, "Ptcl", p =>
        {
            AvfxBinaryWriter.WriteInt(p, "LpSt", 0);
            AvfxBinaryWriter.WriteInt(p, "LpEd", 0);
            AvfxBinaryWriter.WriteInt(p, "PrVT", ParticleVarietyLightModel);
            AvfxBinaryWriter.WriteInt(p, "RBDT", 2);
            AvfxBinaryWriter.WriteInt(p, "RoOT", 2);
            AvfxBinaryWriter.WriteInt(p, "CCOT", 0);
            AvfxBinaryWriter.WriteInt(p, "RMT", 0);
            AvfxBinaryWriter.WriteInt(p, "CulT", cullingMode);
            AvfxBinaryWriter.WriteInt(p, "EnvT", 0);
            AvfxBinaryWriter.WriteInt(p, "DirT", dirRate > 0 ? 1 : 0);
            AvfxBinaryWriter.WriteInt(p, "UVPT", 0);
            AvfxBinaryWriter.WriteInt(p, "DwPr", 1);
            AvfxBinaryWriter.WriteInt(p, "DsDt", 1 /* read scene depth */);
            AvfxBinaryWriter.WriteInt(p, "DsDw", 1 /* opaque physical shell */);
            AvfxBinaryWriter.WriteInt(p, "DsSp", 0);
            AvfxBinaryWriter.WriteInt(p, "Coll", -1);
            AvfxBinaryWriter.WriteInt(p, "bS11", 0);
            AvfxBinaryWriter.WriteInt(p, "bATM", 0);
            AvfxBinaryWriter.WriteInt(p, "bAFg", 0);
            AvfxBinaryWriter.WriteInt(p, "bNea", 0);
            AvfxBinaryWriter.WriteInt(p, "bFar", 0);
            AvfxBinaryWriter.WriteFloat(p, "NeSt", 0f);
            AvfxBinaryWriter.WriteFloat(p, "NeEd", 1f);
            AvfxBinaryWriter.WriteFloat(p, "FaSt", 50f);
            AvfxBinaryWriter.WriteFloat(p, "FaEd", 60f);
            AvfxBinaryWriter.WriteFloat(p, "FaBP", 0f);
            AvfxBinaryWriter.WriteInt(p, "UvSN", 1);
            AvfxBinaryWriter.WriteInt(p, "EvAR", envRate);
            AvfxBinaryWriter.WriteInt(p, "DlAR", dirRate);
            AvfxBinaryWriter.WriteInt(p, "LBAR", 0);
            AvfxBinaryWriter.WriteInt(p, "DOTy", 0);
            AvfxBinaryWriter.WriteFloat(p, "DpOf", 0f);
            AvfxBinaryWriter.WriteInt(p, "bSCt", 0);

            WriteInfiniteLife(p);
            WriteScalarCurve(p, "ARs", 1f);
            WriteIdentityAxis(p, "Scl");
            WriteIdentityAxis(p, "Rot");
            WriteIdentityAxis(p, "Pos");
            WriteWhiteColor(p);

            WriteUvSet(p);
            AvfxBinaryWriter.WriteNested(p, "Data", data => AvfxBinaryWriter.WriteInt(data, "MNO", 0));

            // Keep every slot present: native setup can fault on an incomplete layout.
            // On 7.x LightModel, TC1 alone produced a white surface. TC2 uses TxNo.
            WriteDisabledTexture(p, "TC1");
            WriteColorTexture2(p);
            WriteDisabledTexture(p, "TC3");
            WriteDisabledTexture(p, "TC4");
            WriteDisabledTexture(p, "TN");
            WriteDisabledTexture(p, "TR");
            WriteDisabledTexture(p, "TD");
            WriteDisabledTexture(p, "TP");
        });
    }

    private static void WriteUvSet(BinaryWriter w)
    {
        AvfxBinaryWriter.WriteNested(w, "UvSt", uv =>
        {
            AvfxBinaryWriter.WriteInt(uv, "CUvT", 0);
            AvfxBinaryWriter.WriteNested(uv, "Scl", scl =>
            {
                AvfxBinaryWriter.WriteInt(scl, "ACT", 0);
                AvfxBinaryWriter.WriteInt(scl, "ACTR", 0);
                WriteScalarCurve(scl, "X", 1f);
                WriteScalarCurve(scl, "Y", 1f);
            });
            AvfxBinaryWriter.WriteNested(uv, "Scr", scr =>
            {
                AvfxBinaryWriter.WriteInt(scr, "ACT", 0);
                AvfxBinaryWriter.WriteInt(scr, "ACTR", 0);
                // LightModel adds half a tile to both axes before sampling.
                WriteScalarCurve(scr, "X", -0.5f);
                WriteScalarCurve(scr, "Y", -0.5f);
            });
        });
    }

    private static void WriteColorTexture2(BinaryWriter w)
    {
        const int borderU = TextureBorderClamp, borderV = TextureBorderClamp;

        AvfxBinaryWriter.WriteNested(w, "TC2", t =>
        {
            AvfxBinaryWriter.WriteInt(t, "bEna", 1);
            AvfxBinaryWriter.WriteInt(t, "bC2A", 0);
            AvfxBinaryWriter.WriteInt(t, "bUSC", 0);
            AvfxBinaryWriter.WriteInt(t, "bPFC", 0);
            AvfxBinaryWriter.WriteInt(t, "UvSN", 0);
            AvfxBinaryWriter.WriteInt(t, "TFT", TextureFilterEnable);
            AvfxBinaryWriter.WriteInt(t, "TBUT", borderU);
            AvfxBinaryWriter.WriteInt(t, "TBVT", borderV);
            AvfxBinaryWriter.WriteInt(t, "TCCT", TextureCalcMultiply);
            AvfxBinaryWriter.WriteInt(t, "TCAT", TextureCalcMultiply);
            AvfxBinaryWriter.WriteInt(t, "TxNo", 0);
        });
    }

    private static void WriteTexture(BinaryWriter w, string textureVirtualPath)
    {
        byte[] pathBytes = Encoding.ASCII.GetBytes(textureVirtualPath + "\0");
        AvfxBinaryWriter.WriteChunk(w, "Tex", pathBytes);
    }

    private static void WriteModel(BinaryWriter w, ScreenMesh mesh)
    {
        byte[] vertexBytes = AvfxBinaryWriter.Encode(vw =>
        {
            for (int i = 0; i < mesh.Vertices.Length; i++)
                AvfxBinaryWriter.WriteVertex(vw, in mesh.Vertices[i]);
        });

        byte[] indexBytes = AvfxBinaryWriter.Encode(iw =>
        {
            for (int i = 0; i < mesh.Indices.Length; i++)
                iw.Write(mesh.Indices[i]);
        });

        AvfxBinaryWriter.WriteNested(w, "Modl", m =>
        {
            AvfxBinaryWriter.WriteChunk(m, "VDrw", vertexBytes);
            AvfxBinaryWriter.WriteChunk(m, "VIdx", indexBytes);
        });
    }

    private static void WriteInfiniteLife(BinaryWriter w)
    {
        AvfxBinaryWriter.WriteNested(w, "Life", l =>
        {
            AvfxBinaryWriter.WriteFloat(l, "Val", -1f);
            AvfxBinaryWriter.WriteFloat(l, "ValR", 0f);
            AvfxBinaryWriter.WriteInt(l, "Type", 0);
        });
    }

    private static void WriteIdentityAxis(BinaryWriter w, string tag)
    {
        AvfxBinaryWriter.WriteNested(w, tag, a =>
        {
            AvfxBinaryWriter.WriteInt(a, "ACT", 0);
            AvfxBinaryWriter.WriteInt(a, "ACTR", 0);
        });
    }

    private static void WriteWhiteColor(BinaryWriter w)
    {
        AvfxBinaryWriter.WriteNested(w, "Col", c =>
        {
            AvfxBinaryWriter.WriteNested(c, "RGB", rgb =>
            {
                AvfxBinaryWriter.WriteInt(rgb, "KeyC", 1);
                AvfxBinaryWriter.WriteInt(rgb, "BvPr", 0);
                AvfxBinaryWriter.WriteInt(rgb, "BvPo", 0);
                WriteSingleCurveKey(rgb, 1f, 1f, 1f);
            });
        });
    }

    private static void WriteScalarCurve(BinaryWriter w, string tag, float value)
    {
        AvfxBinaryWriter.WriteNested(w, tag, c =>
        {
            AvfxBinaryWriter.WriteInt(c, "KeyC", 1);
            AvfxBinaryWriter.WriteInt(c, "BvPr", 0);
            AvfxBinaryWriter.WriteInt(c, "BvPo", 0);
            WriteSingleCurveKey(c, 1f, 1f, value);
        });
    }

    private static void WriteSingleCurveKey(BinaryWriter w, float x, float y, float z)
    {
        byte[] key = AvfxBinaryWriter.Encode(kw =>
        {
            kw.Write((short)0);  // Time = 0
            kw.Write((ushort)1); // KeyType = Linear
            kw.Write(x);
            kw.Write(y);
            kw.Write(z);
        });
        AvfxBinaryWriter.WriteChunk(w, "Keys", key);
    }

    private static void WriteDisabledTexture(BinaryWriter w, string tag)
    {
        AvfxBinaryWriter.WriteNested(w, tag, t =>
        {
            AvfxBinaryWriter.WriteInt(t, "bEna", 0);
            AvfxBinaryWriter.WriteInt(t, "TxNo", -1);
        });
    }
}
