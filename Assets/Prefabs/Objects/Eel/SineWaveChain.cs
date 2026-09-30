using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// [ExecuteAlways]
public class SineWaveChain : MonoBehaviour
{
    public Transform rootNode;
    public bool createBones = true;
    public bool isNested = true;
    public int numBones = 20;
    public Vector3 boneRelativeOffset = new Vector3(-0.1f, 0f, 0f);
    public float amplitude = 0.5f;
    public float speed = 1.0f;
    private float totalLength;
    private int nPoints = 0;
    private float offset = 0f;
    // Start is called before the first frame update


    void Awake()
    {
        if (createBones && isNested)
        {
            CreateBoneChain(numBones, boneRelativeOffset);
        }
    }
    void Start()
    {
        nPoints = rootNode.childCount;
        totalLength = 0f;
        foreach (Transform child in rootNode.transform)
        {
            totalLength +=  Mathf.Abs(child.localPosition.x);
        }
    }

    // Update is called once per frame
    void Update()
    {
        offset += Time.deltaTime * speed;
        UpdateChain(isNested);
    }

    public void CreateBoneChain(float numBones, Vector3 boneRelativeOffset)
    {
        var newRootNode = new GameObject("Root");
        newRootNode.transform.parent = transform;
        rootNode = newRootNode.transform;
        var prevBone = rootNode.gameObject;
        for (int i = 1; i < numBones; i++){
            var bone = new GameObject("Bone " + i);
            bone.transform.parent = prevBone.transform;
            bone.transform.localPosition = boneRelativeOffset;
            prevBone = bone;
        }
    }

    void UpdateChain(bool isNested = false, float angleOffset = 0.0f)
    {
        float accLength = 0f;
        var node = rootNode;

        if (isNested)
        {
            while(node.childCount > 0)
            {
                node = node.GetChild(0);
                accLength = UpdateNode(node, angleOffset, accLength);
            }
        } else {
            for(int i = 0; i < rootNode.childCount; i++)
            {
                node = rootNode.GetChild(i);
                UpdateNode(node, angleOffset, accLength);
                accLength = UpdateNode(node, angleOffset, accLength);
            }
        }
    }

    void UpdateChainNested(Transform root, int i, float angleOffset = 0.0f, float accLength = 0f)
    {
        var node = root.GetChild(i);
        UpdateNode(node, angleOffset, accLength);
        if (node.childCount <= 0) return;
        UpdateChainNested(node, 0, angleOffset, accLength + Mathf.Abs(node.localPosition.x));
    }

    float UpdateNode(Transform node, float angleOffset = 0.0f, float accLength = 0f)
    {
        var ratio = 1 - accLength / totalLength;
        var prev = node.localPosition;
        var angle = ratio * (Mathf.PI * 0.5f) + angleOffset;
        var newZ = Mathf.Sin(angle) * amplitude;
        // node.localPosition = new Vector3(prev.x, prev.y, newZ);
        node.rotation = Quaternion.AngleAxis(newZ, new Vector3(0f, 1f, 0f));
        accLength += Mathf.Abs(node.localPosition.x);
        return accLength;
    }
}
