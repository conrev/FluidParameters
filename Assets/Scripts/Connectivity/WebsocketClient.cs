using UnityEngine;
using NativeWebSocket;
using UnityEngine.InputSystem;

public class WebsocketClient : MonoBehaviour
{
    public WebSocket websocket;

    [SerializeField] private string serverAddress = "localhost";
    [SerializeField] private int serverPort = 12345;
    [SerializeField] private string apiVersion = "v1";

    async void Awake()
    {
        Application.runInBackground = true;
        websocket = new WebSocket($"ws://{serverAddress}:{serverPort}/{apiVersion}");

        websocket.OnOpen += () => Debug.Log("Connection open!");
        websocket.OnError += (e) => Debug.Log("Error! " + e);
        websocket.OnClose += (code) => Debug.Log("Connection closed!");

        websocket.OnMessage += (bytes) =>
        {
            var message = System.Text.Encoding.UTF8.GetString(bytes);
            Debug.Log("Received: " + message);
        };

        await websocket.Connect();

    }

    async void SendWebSocketMessage()
    {
        if (websocket.State == WebSocketState.Open)
        {
            await websocket.SendText("plain text message");
        }
    }

    async public void SendJson(string json)
    {
        if (websocket.State == WebSocketState.Open)
        {
            await websocket.SendText(json);
        }
    }

    private async void OnApplicationQuit()
    {
        await websocket.Close();
    }
}
