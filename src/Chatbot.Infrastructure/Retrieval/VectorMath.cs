using System.Numerics;

namespace Chatbot.Infrastructure.Retrieval;

/// <summary>Vector operations used by embedding generation and retrieval scoring.</summary>
internal static class VectorMath
{
    /// <summary>
    /// Cosine similarity of two vectors, in the range -1 to 1.
    /// </summary>
    /// <remarks>
    /// Both stored and query embeddings are unit length, so this reduces to a dot product.
    /// The magnitudes are still divided out rather than assumed, because a vector written by a
    /// future generator that does not normalise would otherwise score nonsense silently.
    /// </remarks>
    public static double CosineSimilarity(float[] left, float[] right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        if (left.Length != right.Length || left.Length == 0)
        {
            return 0d;
        }

        var dot = 0f;
        var leftMagnitude = 0f;
        var rightMagnitude = 0f;

        var width = Vector<float>.Count;
        var i = 0;

        // SIMD path: retrieval scores thousands of vectors per question, so this is the hot loop.
        if (Vector.IsHardwareAccelerated && left.Length >= width)
        {
            var dotVector = Vector<float>.Zero;
            var leftVector = Vector<float>.Zero;
            var rightVector = Vector<float>.Zero;

            for (; i <= left.Length - width; i += width)
            {
                var l = new Vector<float>(left, i);
                var r = new Vector<float>(right, i);

                dotVector += l * r;
                leftVector += l * l;
                rightVector += r * r;
            }

            dot = Vector.Dot(dotVector, Vector<float>.One);
            leftMagnitude = Vector.Dot(leftVector, Vector<float>.One);
            rightMagnitude = Vector.Dot(rightVector, Vector<float>.One);
        }

        for (; i < left.Length; i++)
        {
            dot += left[i] * right[i];
            leftMagnitude += left[i] * left[i];
            rightMagnitude += right[i] * right[i];
        }

        if (leftMagnitude <= 0f || rightMagnitude <= 0f)
        {
            return 0d;
        }

        return dot / (Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude));
    }

    /// <summary>Scales a vector to unit length in place. A zero vector is left unchanged.</summary>
    public static void NormaliseInPlace(float[] vector)
    {
        ArgumentNullException.ThrowIfNull(vector);

        var sumOfSquares = 0d;
        foreach (var value in vector)
        {
            sumOfSquares += value * value;
        }

        if (sumOfSquares <= 0d)
        {
            return;
        }

        var magnitude = (float)Math.Sqrt(sumOfSquares);
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] /= magnitude;
        }
    }
}
