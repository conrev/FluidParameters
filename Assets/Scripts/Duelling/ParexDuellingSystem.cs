using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json;


namespace Parex
{
    [RequireComponent(typeof(WebsocketClient))]
    public class ParexDuellingSystem : MonoBehaviour
    {
        [SerializeField] ResultUI resultUI;
        [SerializeField] DuelUI duelUI;
        [SerializeField] PhaseUI phaseUI;

        [SerializeField]
        ParexRunPlayer simulationPlayer;

        [Tooltip("Optional. When assigned, the scenario-card result panel is shown; otherwise the plain text " +
                 "summary on ResultUI is used.")]
        [SerializeField]
        ParexResultUI resultPanel;

        [Tooltip("Shared checkpoint scrubber, shown during duels and the result.")]
        [SerializeField]
        ParexTimeline timeline;

        [Header("Duel Configuration")]
        [Tooltip("Number of warmup duels to run before the Bayesian optimisation duels.")]
        [SerializeField] private int warmupDuels = 10;

        [Tooltip("Number of Bayesian optimisation duels to run.")]
        [SerializeField] private int BODuels = 30;

        [Tooltip("If true, the sides of the duel are randomised; otherwise, the incumbent is always option B.")]
        [SerializeField] private bool randomiseSides = true;

        private string _duelId = "";
        private bool _duelStarted = false;
        private ParexDuelRequest _currentDuelData;
        private WebsocketClient _socket;
        private List<ParexRunHeader> simulationCatalogue;
        private ResolvedResult _resolvedResult;


        // Start is called once before the first execution of Update after the MonoBehaviour is created
        void Start()
        {
            duelUI.gameObject.SetActive(false);
            resultUI.gameObject.SetActive(false);
            resultPanel.gameObject.SetActive(false);

            _socket = GetComponent<WebsocketClient>();
            _socket.websocket.OnMessage += (bytes) =>
            {
                var message = System.Text.Encoding.UTF8.GetString(bytes);
                Delegate(message);
            };

            duelUI.DisableChoices();
            StartPBOSession();
        }


        void StartPBOSession()
        {
            simulationCatalogue = ParexRunLibrary.LoadCatalogue("Checkpoints");
            var paramSpace = ParexParameterSpace.FromHeaders(simulationCatalogue);

            InitRequest initRequest = new InitRequest
            {
                type = "init",
                parameters = paramSpace.ToJson(),
                n_init = warmupDuels,
                n_bo = BODuels,
                randomiseSides = true
            };

            _socket.SendJson(JsonUtility.ToJson(initRequest));

            if (timeline != null)
            {
                timeline.SetPlayer(simulationPlayer);
            }
        }


        private void ShowSelectionPreview(string choice)
        {
            var parameterSet = choice == "A" ? _currentDuelData.optionA : _currentDuelData.optionB;
            var header = ParexRunLibrary.FindRun(simulationCatalogue, parameterSet);

            // Unlock before opening: Open raises OnRunOpened, and we want that re-range to see the unlocked
            // state rather than leave the controls greyed until something else refreshes them.
            if (timeline != null) timeline.SetInteractable(true);

            simulationPlayer.Open(header.RunName);   // ParexTimeline re-ranges itself via OnRunOpened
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
            var duelData = JsonConvert.DeserializeObject<ParexDuelRequest>(json);

            if (!_duelStarted)
            {
                _duelStarted = true;
                duelUI.gameObject.SetActive(true);
                if (timeline != null) timeline.Show();
                Debug.Log($"Duel Started with ID: {duelData.duelId}");
                duelUI.onChoiceCommitted += SendChoice;
                duelUI.onChoiceSelected += ShowSelectionPreview;

            }
            Debug.Log("Duel Data Received: " + json);
            _duelId = duelData.duelId;
            _currentDuelData = duelData;
            duelUI.UpdateChoices(duelData);
            simulationPlayer.ClearFluid();

            // ClearFluid empties the view but leaves the previous run's container open, so the timeline would
            // still happily scrub and play it. Lock it until a choice is made, or the last duel's answer bleeds
            // into the new question.
            if (timeline != null) timeline.SetInteractable(false);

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

            var result = JsonConvert.DeserializeObject<ParexResult>(json);
            Debug.Log($"Result Received: {json}");

            // Resolve every scenario (and the best) to a run once; Phase 3's cards will read this.
            _resolvedResult = ResolvedResult.Resolve(result, simulationCatalogue);

            if (_resolvedResult.BestHeader != null)
            {
                simulationPlayer.Open(_resolvedResult.BestHeader.RunName);
            }
            else
            {
                Debug.LogWarning("Parex: could not resolve the optimal parameter to a run.");
            }

            if (timeline != null)
            {
                timeline.Show();

                // The result is meant to be explored, so lift the duel-phase lock.
                timeline.SetInteractable(true);
            }

            if (resultPanel != null)
            {
                resultPanel.gameObject.SetActive(true);
                resultPanel.Show(_resolvedResult, simulationPlayer);
            }
            else
            {
                resultUI.gameObject.SetActive(true);
                resultUI.SetResultText(SummariseResult(_resolvedResult));
            }
        }

        // Placeholder text summary for Phase 1/2 -- the scenario cards (Phase 3) will replace this. Keeps the
        // scene functional and confirms parse + resolution end to end.
        private static string SummariseResult(ResolvedResult resolved)
        {
            var text = new System.Text.StringBuilder();
            var result = resolved.Result;

            var count = result.scenarios != null ? result.scenarios.Count : 0;
            var status = result.convergence != null ? result.convergence.status : "?";

            text.AppendLine($"{result.totalComparison} comparisons → {count} reconstruction(s) [{status}]");
            text.AppendLine();

            foreach (var rs in resolved.Scenarios)
            {
                var s = rs.Scenario;
                var run = rs.Resolved ? rs.RunName + (rs.ExactMatch ? "" : " (nearest)") : "(no run)";

                text.AppendLine($"{s.id}: {s.share * 100f:0.#}%  (near-best {s.probNearBest * 100f:0}%)  → {run}");
            }

            return text.ToString();
        }
    }
}
