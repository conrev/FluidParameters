using System.Collections.Generic;

[System.Serializable]
public struct DuelRequest
{
    public string type;
    public string duelId;
    public string phase;
    public Progress progress;
    public Candidate optionA;
    public Candidate optionB;
}

[System.Serializable]
public struct ParexDuelRequest
{
    public string type;
    public string duelId;
    public string phase;
    public Progress progress;                      // your existing struct is fine
    public Dictionary<string, float> optionA;
    public Dictionary<string, float> optionB;
}


[System.Serializable]
public struct Candidate
{
    public float Qin;
    public float Qout;
}

[System.Serializable]
public struct Progress
{
    public int current;
    public int total;
}

[System.Serializable]
public struct DuelResponse
{
    public string duelId;
    public string choice;
}

[System.Serializable]
public struct ServerResponse
{
    public string type;
}

[System.Serializable]
public struct OptimisationResult
{
    public string type;
    public Candidate optimalParameter;
}

// The Parex result is now the richer ParexResult (see ResultData.cs) — a posterior over competing
// reconstructions, not a single point.

[System.Serializable]
public struct InitRequest
{
    public string type;

    public string parameters;

    public int n_init;

    public int n_bo;
    public bool randomiseSides;
}
