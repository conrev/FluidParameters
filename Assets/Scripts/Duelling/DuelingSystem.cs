using UnityEngine;

[RequireComponent(typeof(WebsocketClient))]
public class DuelingSystem : MonoBehaviour
{
    [SerializeField] ResultUI resultUI;
    [SerializeField] DuelUI duelUI;
    [SerializeField] PhaseUI phaseUI;


    private string _duelId = "";
    private bool _duelStarted = false;
    private DuelRequest _currentDuelData;
    private WebsocketClient _socket;
    private SimulationRepository _simulationRepository;
    private SimulationController _simulationController;

    public void Start()
    {
        duelUI.gameObject.SetActive(false);
        resultUI.gameObject.SetActive(false);

        _socket = GetComponent<WebsocketClient>();
        _socket.websocket.OnMessage += (bytes) =>
        {
            var message = System.Text.Encoding.UTF8.GetString(bytes);
            Delegate(message);
        };

        _simulationRepository = GameObject.FindGameObjectWithTag("SimulationRepo").GetComponent<SimulationRepository>();
        _simulationController = GameObject.FindGameObjectWithTag("SimulationController").GetComponent<SimulationController>();
        duelUI.DisableChoices();
    }


    private void ShowSelectionPreview(string choice)
    {
        var chosenCandidate = choice == "A" ? _currentDuelData.optionA : _currentDuelData.optionB;

        SimulationParameter param = new SimulationParameter
        {
            q = chosenCandidate.Qin
        };
        var run = _simulationRepository.RetrieveSimulationRun(SimulationParameter.ConstructCanonicalParameter(param));
        _simulationController.LoadIntoSimulation(run);

    }

    private void Delegate(string message)
    {
        var response = JsonUtility.FromJson<ServerResponse>(message);
        if (response.type == "duel")
        {
            UpdateDuel(message);
        }
        else if (response.type == "result")
        {
            ShowResult(message);
        }

    }

    private void UpdateDuel(string json)
    {
        var duelData = JsonUtility.FromJson<DuelRequest>(json);

        if (!_duelStarted)
        {
            _duelStarted = true;
            duelUI.gameObject.SetActive(true);
            Debug.Log($"Duel Started with ID: {duelData.duelId}");
            duelUI.onChoiceCommitted += SendChoice;
            duelUI.onChoiceSelected += ShowSelectionPreview;

        }
        Debug.Log("Duel Data Received: " + json);
        _duelId = duelData.duelId;
        _currentDuelData = duelData;
        _simulationController.ResetSimulation();
        duelUI.UpdateChoices(duelData);
        phaseUI.UpdatePhaseUI(duelData.progress, duelData.phase);
        duelUI.EnableChoices();
    }

    private void SendChoice(string choice)
    {
        if (_duelStarted)
        {
            var choiceData = new DuelResponse
            {
                duelId = _duelId,
                choice = choice
            };

            string jsonChoiceData = JsonUtility.ToJson(choiceData);
            Debug.Log($"Sending choice data: {jsonChoiceData}");
            _socket.SendJson(jsonChoiceData);
            duelUI.DisableChoices();
        }
    }

    private void ShowResult(string json)
    {
        if (!_duelStarted)
        {
            Debug.LogError("Result Received Without Duel Session");
            return;
        }
        duelUI.gameObject.SetActive(false);
        resultUI.gameObject.SetActive(true);
        var resultData = JsonUtility.FromJson<OptimisationResult>(json);
        Debug.Log(resultData);
        SimulationParameter param = new SimulationParameter
        {
            q = resultData.optimalParameter.Qin
        };
        var run = _simulationRepository.RetrieveSimulationRun(SimulationParameter.ConstructCanonicalParameter(param));
        _simulationController.LoadIntoSimulation(run);
        resultUI.SetResultText($"Qin: {resultData.optimalParameter.Qin} \nQout: {resultData.optimalParameter.Qout}");
    }
}
