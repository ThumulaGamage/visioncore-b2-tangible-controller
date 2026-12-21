// SkinnedPieces.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// Reads the arm and the body from Resources/Hands (Arm.bytes, Body.bytes) and puts them on a skeleton.
// File: the bone names, then for every piece its name, points, normals, texture coordinates, bone weights and triangles.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public class SkinnedPieces
{
    class Piece { public string name; public Vector3[] points, normals; public Vector2[] uv; public BoneWeight[] weights; public int[] triangles; }

    public string[] BoneNames { get; private set; }
    readonly List<Piece> pieces = new List<Piece>();

    /// <summary>Returns null, with an error message, if the file is missing.</summary>
    public static SkinnedPieces Load(string file)
    {
        var data = Resources.Load<TextAsset>("Hands/" + file);
        if (data == null) { Debug.LogError("Assets/Resources/Hands/" + file + ".bytes is missing."); return null; }
        var result = new SkinnedPieces();
        using var r = new BinaryReader(new MemoryStream(data.bytes));
        string Name() => System.Text.Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
        result.BoneNames = new string[r.ReadInt32()];
        for (int i = 0; i < result.BoneNames.Length; i++) result.BoneNames[i] = Name();
        int count = r.ReadInt32();
        for (int k = 0; k < count; k++)
        {
            var p = new Piece { name = Name() };
            int n = r.ReadInt32(), corners = r.ReadInt32();
            p.points = new Vector3[n]; p.normals = new Vector3[n]; p.uv = new Vector2[n]; p.weights = new BoneWeight[n]; p.triangles = new int[corners];
            for (int i = 0; i < n; i++) p.points[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < n; i++) p.normals[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < n; i++) p.uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < n; i++) p.weights[i] = new BoneWeight { weight0 = r.ReadSingle(), weight1 = r.ReadSingle(), weight2 = r.ReadSingle(), weight3 = r.ReadSingle() };
            for (int i = 0; i < n; i++)
            {
                p.weights[i].boneIndex0 = r.ReadByte(); p.weights[i].boneIndex1 = r.ReadByte();
                p.weights[i].boneIndex2 = r.ReadByte(); p.weights[i].boneIndex3 = r.ReadByte();
            }
            for (int i = 0; i < corners; i++) p.triangles[i] = r.ReadInt32();
            result.pieces.Add(p);
        }
        return result;
    }

    /// <summary>Creates the renderers. "mirror" swaps left and right. New meshes are added to "owned": destroy them later.</summary>
    public Renderer[] Build(Transform parent, Transform[] bones, Matrix4x4[] bind, Func<string, Material> material, bool mirror, List<UnityEngine.Object> owned)
    {
        var renderers = new Renderer[pieces.Count];
        for (int k = 0; k < pieces.Count; k++)
        {
            Piece p = pieces[k];
            Vector3[] points = p.points, normals = p.normals;
            int[] triangles = p.triangles;
            if (mirror)
            {
                points = Array.ConvertAll(points, a => new Vector3(-a.x, a.y, a.z));
                normals = Array.ConvertAll(normals, a => new Vector3(-a.x, a.y, a.z));
                triangles = (int[])triangles.Clone();
                Array.Reverse(triangles);                         // a mirrored triangle has to be wound the other way
            }
            var mesh = new Mesh { name = p.name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = points; mesh.normals = normals; mesh.uv = p.uv; mesh.triangles = triangles;
            mesh.boneWeights = p.weights; mesh.bindposes = bind;
            mesh.RecalculateTangents();
            owned.Add(mesh);

            var piece = new GameObject(p.name).AddComponent<SkinnedMeshRenderer>();
            piece.transform.SetParent(parent, false);
            piece.sharedMesh = mesh;
            piece.bones = bones;
            piece.rootBone = bones[0];
            piece.quality = SkinQuality.Bone4;
            piece.updateWhenOffscreen = true;
            piece.sharedMaterial = material(p.name);
            renderers[k] = piece;
        }
        return renderers;
    }

    /// <summary>texture: name of the pictures in Resources/Hands, for example Skin -> Skin_color, Skin_normal and (optional) Skin_gloss.</summary>
    public static Material NewMaterial(Color color, float metallic, float smoothness, string texture = null)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
        if (texture == null) return m;
        m.SetTexture("_BaseMap", Resources.Load<Texture2D>("Hands/" + texture + "_color"));
        var bumps = Resources.Load<Texture2D>("Hands/" + texture + "_normal");
        if (bumps != null) { m.SetTexture("_BumpMap", bumps); m.EnableKeyword("_NORMALMAP"); }
        var gloss = Resources.Load<Texture2D>("Hands/" + texture + "_gloss");
        if (gloss != null) { m.SetTexture("_MetallicGlossMap", gloss); m.EnableKeyword("_METALLICSPECGLOSSMAP"); }
        return m;
    }
}
