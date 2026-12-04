using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using ModCloset2.Fit;
using CsCharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using CsGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using CsSceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace ModCloset2.Game;

/// <summary>
/// The pose a character stands in now, as skin matrices per bone (plan phase 5), for the fit check in your current
/// pose. Read the way <see cref="ModCloset2.OnYou.Game.Bones"/> reads the skeleton; the pose as made comes from each
/// partial skeleton's reference pose. Framework thread (it reads game memory). Never throws; empty when there is no
/// skeleton.
/// </summary>
public static unsafe class PoseReader
{
    public static Dictionary<string, Matrix4x4> Read(nint gameObject)
    {
        var result = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        try
        {
            if (gameObject == nint.Zero)
                return result;
            var draw = ((CsGameObject*)gameObject)->DrawObject;
            if (draw == null || ((CsSceneObject*)draw)->GetObjectType() != ObjectType.CharacterBase)
                return result;
            var skeleton = ((CsCharacterBase*)draw)->Skeleton;
            if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount is <= 0 or > 32)
                return result;

            for (var i = 0; i < skeleton->PartialSkeletonCount; ++i)
            {
                var poses = skeleton->PartialSkeletons[i].HavokPoses;
                if (poses.Length == 0 || poses[0] == 0)
                    continue;
                var pose  = (hkaPose*)poses[0];
                var havok = pose->Skeleton;
                if (havok == null || havok->Bones.Data == null || pose->ModelPose.Data == null || havok->ReferencePose.Data == null || havok->ParentIndices.Data == null)
                    continue;
                var count = Math.Min(Math.Min(havok->Bones.Length, pose->ModelPose.Length), Math.Min(havok->ReferencePose.Length, havok->ParentIndices.Length));
                if (count <= 0 || count > 2048)
                    continue;

                var names     = new string[count];
                var parents   = new int[count];
                var reference = new Posing.Qs[count];
                var now       = new Posing.Qs[count];
                for (var b = 0; b < count; ++b)
                {
                    names[b]     = havok->Bones.Data[b].Name.String ?? string.Empty;
                    parents[b]   = havok->ParentIndices.Data[b];
                    reference[b] = Qs(havok->ReferencePose.Data[b]);
                    now[b]       = Qs(pose->ModelPose.Data[b]);
                }

                // a bone in two partial skeletons (j_kao) is taken from the first, the body's
                foreach (var (name, skin) in Posing.SkinMatrices(names, parents, reference, now))
                    result.TryAdd(name, skin);
            }
        }
        catch (Exception)
        {
            result.Clear();
        }

        return result;
    }

    private static Posing.Qs Qs(hkQsTransformf t)
        => new(new Vector3(t.Translation.X, t.Translation.Y, t.Translation.Z),
            new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W),
            new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z));
}
