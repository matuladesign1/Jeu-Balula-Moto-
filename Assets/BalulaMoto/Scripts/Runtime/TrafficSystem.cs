// BALULA MOTO — circulation : trajets, véhicules PNJ (taxis, minibus, bus, camions, motos), piétons,
// densité selon l'heure, pannes, embouteillages, poursuite et escorte de police scénarisées.
using System.Collections.Generic;
using BalulaMoto.Core;
using UnityEngine;

namespace BalulaMoto.Runtime
{
    public class TrafficPath
    {
        public string Name;
        public readonly List<Vector3> Points = new List<Vector3>();
        public TrafficLightController Light;
        public readonly List<float> StopS = new List<float>();
        public readonly List<LightAxis> StopAxes = new List<LightAxis>();
        public float Length { get; private set; }
        /// <summary>Grande rue ou rue goudronnée : la circulation y est plus dense.</summary>
        public bool Major;
        /// <summary>Positions (le long de la boucle) où taxis et bus s'arrêtent pour prendre des clients ; null = pas encore cherché.</summary>
        public List<float> Service;
        private Vector3 boundsMin, boundsMax;
        private float[] cumulative;

        /// <summary>Cherche les arrêts situés au bord de cette rue (une fois par boucle, dans chaque sens).</summary>
        public void FindService()
        {
            Service = new List<float>();
            if (Length < 40f) return;
            foreach (ClientStop cs in ClientStop.All)
            {
                if (cs == null) continue;
                Vector3 p = cs.transform.position;
                if (p.x < boundsMin.x - 18f || p.x > boundsMax.x + 18f || p.z < boundsMin.z - 18f || p.z > boundsMax.z + 18f) continue;
                // La boucle fait l'aller puis le retour : un arrêt sert les deux sens
                for (int half = 0; half < 2; half++)
                {
                    float s0 = half * Length * 0.5f, s1 = s0 + Length * 0.5f, best = -1f, bestD = 17f * 17f;
                    for (float s = s0; s < s1; s += 3f)
                    {
                        Vector3 q = PositionAt(s);
                        float d = (q.x - p.x) * (q.x - p.x) + (q.z - p.z) * (q.z - p.z);
                        if (d < bestD) { bestD = d; best = s; }
                    }
                    if (best >= 0f) Service.Add(best);
                }
            }
        }

        public void Build()
        {
            int n = Points.Count;
            cumulative = new float[n + 1];
            cumulative[0] = 0f;
            for (int i = 0; i < n; i++)
                cumulative[i + 1] = cumulative[i] + Vector3.Distance(Points[i], Points[(i + 1) % n]);
            Length = cumulative[n];
            boundsMin = new Vector3(float.MaxValue, 0f, float.MaxValue);
            boundsMax = new Vector3(float.MinValue, 0f, float.MinValue);
            foreach (Vector3 q in Points) { boundsMin = Vector3.Min(boundsMin, q); boundsMax = Vector3.Max(boundsMax, q); }
        }

        public Vector3 PositionAt(float s)
        {
            if (Points.Count == 0 || Length <= 0f) return Vector3.zero;
            s = Mathf.Repeat(s, Length);
            int lo = 0, hi = Points.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (cumulative[mid] <= s) lo = mid; else hi = mid - 1;
            }
            float segLen = cumulative[lo + 1] - cumulative[lo];
            float t = segLen > 0f ? (s - cumulative[lo]) / segLen : 0f;
            return Vector3.Lerp(Points[lo], Points[(lo + 1) % Points.Count], t);
        }

        public Vector3 DirectionAt(float s)
        {
            Vector3 d = PositionAt(s + 2f) - PositionAt(s - 0.5f);
            return d.sqrMagnitude > 0.0001f ? d.normalized : Vector3.forward;
        }

        public float ClosestS(Vector3 p)
        {
            return ClosestS(p, 1f);
        }

        /// <summary>Abscisse du point le plus proche, échantillonnée tous les « step » mètres (destinations IA).</summary>
        public float ClosestS(Vector3 p, float step)
        {
            float best = 0f, bestD = float.MaxValue;
            for (float s = 0f; s < Length; s += step)
            {
                float d = (PositionAt(s) - p).sqrMagnitude;
                if (d < bestD) { bestD = d; best = s; }
            }
            return best;
        }

        public void AddStop(Vector3 stopPoint, LightAxis axis, TrafficLightController light)
        {
            Light = light;
            StopS.Add(ClosestS(stopPoint));
            StopAxes.Add(axis);
        }

        /// <summary>Boucle fermée passant par les coins donnés, avec virages arrondis.</summary>
        public static TrafficPath Loop(string name, IList<Vector3> corners, float radius)
        {
            TrafficPath p = new TrafficPath { Name = name, Major = true };
            int n = corners.Count;
            for (int i = 0; i < n; i++)
            {
                Vector3 prev = corners[(i - 1 + n) % n], c = corners[i], next = corners[(i + 1) % n];
                Vector3 a = c + (prev - c).normalized * Mathf.Min(radius, Vector3.Distance(prev, c) * 0.45f);
                Vector3 b = c + (next - c).normalized * Mathf.Min(radius, Vector3.Distance(next, c) * 0.45f);
                for (int k = 0; k <= 4; k++)
                {
                    float t = k / 4f;
                    p.Points.Add((1 - t) * (1 - t) * a + 2 * (1 - t) * t * c + t * t * b);
                }
            }
            p.Build();
            return p;
        }
    }

    public class AIVehicle : MonoBehaviour
    {
        public AIVehicleType Type;
        public TrafficPath Path;
        public float S;
        public float Speed;
        public float Cruise;
        public float Length = 4f;
        public bool BrokenDown;
        public float BreakdownTimer;
        public bool Special;
        public bool IgnoreLights;
        public bool Pursuing;
        public bool Sirens;
        public Transform PursuitTarget;
        public Rigidbody Rb;
        public List<Renderer> BrakeLights = new List<Renderer>();
        public List<Renderer> Hazards = new List<Renderer>();
        public List<Transform> Wheels = new List<Transform>();
        public float BlockedTime;
        public float HonkCooldown;
        // Phares, faisceau et détails (roues, inscriptions) : gérés selon la nuit et la distance
        public Renderer HeadLights, Beam, TailGlow;
        public Renderer[] Detail;
        public bool DetailShown = true;
        // Taxis et bus : arrêt aux arrêts pour prendre et déposer des clients
        public float Dwell, StopCooldown, Side, ServiceTarget = -1f;
        public bool WillStop, Dwelling;
        // Destination de la course en cours : le véhicule roule vers elle, s'y arrête, dépose ses clients,
        // puis choisit la suivante. Sans graphe routier, seules les destinations de sa propre boucle sont joignables.
        // DestS : -1 = à assigner, -2 = aucune destination joignable sur cette boucle.
        public PlaceRef Destination;
        public float DestS = -1f;
        public bool DestArrived;
        private float wheelSpin;
        private int brakeShown = -1;

        public bool TakesClients
        {
            get
            {
                return Type == AIVehicleType.TaxiJaune || Type == AIVehicleType.MinibusJaune || Type == AIVehicleType.MinibusBlanc ||
                       Type == AIVehicleType.BusTransco || Type == AIVehicleType.MotoTaxi || Type == AIVehicleType.TricycleTaxi;
            }
        }

        public void UpdateVisuals(bool braking, float dt)
        {
            if (DetailShown)
            {
                wheelSpin += Speed / 0.35f * dt * Mathf.Rad2Deg;
                foreach (Transform w in Wheels) w.localRotation = Quaternion.AngleAxis(wheelSpin, Vector3.right);
            }
            // Feux arrière : forts au freinage, allumés (plus faibles) dès qu'il fait nuit
            int state = braking ? 2 : (Night.Dark ? 1 : 0);
            if (state != brakeShown)
            {
                brakeShown = state;
                foreach (Renderer r in BrakeLights) Mats.SetLamp(r, new Color(1f, 0.08f, 0.05f), state > 0, state == 2 ? 2.6f : 1.1f);
            }
            bool blink = (BrokenDown || Sirens || Dwelling) && Mathf.Repeat(Time.time, 0.7f) < 0.35f;
            for (int i = 0; i < Hazards.Count; i++)
            {
                Color c = Sirens ? (i % 2 == 0 ? new Color(1f, 0.05f, 0.05f) : new Color(0.1f, 0.3f, 1f)) : new Color(1f, 0.55f, 0.05f);
                bool on = Sirens ? (i % 2 == 0 ? blink : !blink) : blink;
                Mats.SetLamp(Hazards[i], c, on, 3f);
            }
        }
    }

    public class Walker : MonoBehaviour
    {
        public TrafficPath Path;
        public float S;
        public float Speed = 1.3f;
    }

    public class TrafficManager : MonoBehaviour
    {
        public static TrafficManager Instance;
        public readonly List<TrafficPath> Paths = new List<TrafficPath>();
        public readonly List<AIVehicle> Vehicles = new List<AIVehicle>();
        public readonly List<Walker> Walkers = new List<Walker>();
        public RaycastVehicle Player;
        private int targetCount = 16;
        private int seed = 100;
        private float densityTimer;
        private float hour = 8f;

        public static TrafficManager Create(Transform parent)
        {
            GameObject g = new GameObject("Circulation");
            g.transform.SetParent(parent, false);
            Instance = g.AddComponent<TrafficManager>();
            return Instance;
        }

        public void Init(List<TrafficPath> paths, List<TrafficPath> walkPaths, int walkers)
        {
            Paths.AddRange(paths);
            // Avec les personnages réalistes, les piétons sont gérés par la foule (CrowdSystem)
            if (HumanLibrary.Available) walkers = 0;
            if (walkPaths != null && walkPaths.Count > 0 && walkers > 0)
            {
                for (int i = 0; i < walkers; i++)
                {
                    TrafficPath wp = walkPaths[i % walkPaths.Count];
                    string[] outfits = { "pagne", "civil", "etudiant", "costume", "travail", "uniforme", "vendeur" };
                    GameObject h = VehicleBuilder.BuildHuman(transform, Vector3.zero, outfits[i % outfits.Length], false, 500 + i, false);
                    HumanFigure f = h.GetComponent<HumanFigure>();
                    if (f != null) f.Walking = true;
                    Walker w = h.AddComponent<Walker>();
                    w.Path = wp;
                    w.S = Random.Range(0f, wp.Length);
                    w.Speed = Random.Range(1.0f, 1.6f);
                    Walkers.Add(w);
                }
            }
        }

        /// <summary>Plus de circulation aux heures de pointe, moins la nuit.</summary>
        public void UpdateDensity(float h)
        {
            hour = h;
            bool rush = (h >= 6.5f && h < 9f) || (h >= 16f && h < 19f);
            bool night = h >= 21f || h < 5f;
            // Kinshasa : circulation dense, embouteillages aux heures de pointe
            // (4.2) circulation pleine : environ 80 véhicules autour du joueur en journée, 100 aux heures de pointe
            targetCount = rush ? 100 : (night ? 45 : 80);
            if (GameSettings.Quality == 0) targetCount = Mathf.RoundToInt(targetCount * 0.5f);
            else if (GameSettings.Quality == 2) targetCount = Mathf.RoundToInt(targetCount * 1.15f);
            BalulaGame g = BalulaGame.Instance;
            bool rain = g != null && g.Env != null && g.Env.RainIntensity > 0.3f;
            if (CrowdSystem.Instance != null) CrowdSystem.Instance.SetTimeOfDay(h, rain);
        }

        private AIVehicleType RandomType()
        {
            // Kinshasa : beaucoup de taxis jaunes, de minibus et de motos-taxis ; bus TRANSCO partout (8 %)
            float r = Random.value;
            if (r < 0.19f) return AIVehicleType.TaxiJaune;
            if (r < 0.32f) return AIVehicleType.MinibusJaune;
            if (r < 0.52f) return AIVehicleType.MotoTaxi;
            if (r < 0.57f) return AIVehicleType.Berline;
            // Voitures génériques (coupé, citadine, SUV) : dans toutes les rues et sur le goudron
            if (r < 0.61f) return AIVehicleType.VoitureCoupe;
            if (r < 0.66f) return AIVehicleType.VoitureCitadine;
            if (r < 0.70f) return AIVehicleType.VoitureSUV;
            if (r < 0.73f) return AIVehicleType.MinibusBlanc;
            if (r < 0.80f) return AIVehicleType.BusTransco;
            if (r < 0.83f) return AIVehicleType.CamionRemorque;
            if (r < 0.86f) return AIVehicleType.CamionCiterne;
            if (r < 0.90f) return AIVehicleType.Pickup;
            if (r < 0.95f) return AIVehicleType.QuatreQuatre;
            return AIVehicleType.TricycleTaxi;
        }

        public AIVehicle Spawn(AIVehicleType type, TrafficPath path, float s, float cruise)
        {
            float length;
            List<Renderer> brake, hazards;
            List<Transform> wheels;
            GameObject g = VehicleBuilder.BuildTraffic(transform, type, seed++, out length, out brake, out hazards, out wheels);
            AIVehicle v = g.AddComponent<AIVehicle>();
            v.Type = type;
            v.Path = path;
            v.S = s;
            v.Cruise = cruise;
            v.Length = length;
            v.Rb = g.GetComponent<Rigidbody>();
            v.BrakeLights = brake;
            v.Hazards = hazards;
            v.Wheels = wheels;
            TrafficOptimizer.Optimize(v);
            if (path != null)
            {
                g.transform.position = path.PositionAt(s);
                g.transform.rotation = Quaternion.LookRotation(path.DirectionAt(s));
            }
            Vehicles.Add(v);
            AssignDestination(v);
            return v;
        }

        /// <summary>Catégories de lieux où chaque type de véhicule peut aller : les camions livrent aux marchés,
        /// gares et stations ; les taxis, bus et motos-taxis desservent les arrêts et les lieux de référence ;
        /// les voitures privées vont aux quartiers, commerces et lieux de visite.</summary>
        private static bool DestinationFits(AIVehicleType t, PlaceRef p)
        {
            string c = p.Category ?? "";
            switch (t)
            {
                case AIVehicleType.CamionRemorque:
                case AIVehicleType.CamionCiterne:
                    return c == "marche" || c == "gare" || c == "commerce" || c == "carburant" || c == "quartier";
                case AIVehicleType.TaxiJaune:
                case AIVehicleType.MinibusJaune:
                case AIVehicleType.MinibusBlanc:
                case AIVehicleType.BusTransco:
                case AIVehicleType.MotoTaxi:
                case AIVehicleType.TricycleTaxi:
                    return c == "arret" || c == "marche" || c == "gare" || c == "tourisme" || c == "eglise" ||
                           c == "ecole" || c == "sante" || c == "commerce" || c == "quartier" || c == "repere";
                default:
                    return c == "quartier" || c == "commerce" || c == "marche" || c == "tourisme" ||
                           c == "eglise" || c == "ecole" || c == "repere" || c == "arret";
            }
        }

        /// <summary>Choisit une vraie destination pour le véhicule : un lieu de référence (arrêt, marché, gare,
        /// station, quartier, monument...) situé au bord de sa boucle, devant lui. Le véhicule y roule, s'y arrête,
        /// dépose ses clients, puis choisit la suivante. Sans graphe routier, un véhicule ne peut rejoindre que
        /// les lieux de sa propre boucle : les destinations sont donc toujours des lieux que sa boucle dessert.</summary>
        private void AssignDestination(AIVehicle v)
        {
            v.Destination = null;
            v.DestS = -2f;
            v.DestArrived = false;
            if (v.Path == null || v.Path.Length < 60f) return;
            BalulaGame g = BalulaGame.Instance;
            if (g == null || g.World == null || g.World.Places == null || g.World.Places.Count == 0) return;
            List<PlaceRef> places = g.World.Places;
            for (int pass = 0; pass < 2; pass++)
            {
                PlaceRef best = null;
                float bestS = 0f, bestScore = 0f;
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    PlaceRef p = places[Random.Range(0, places.Count)];
                    if (p == null) continue;
                    if (pass == 0 && !DestinationFits(v.Type, p)) continue;
                    Vector3 wp = WorldGeo.ToWorld(p, 0f);
                    float s = v.Path.ClosestS(wp, 4f);
                    float d2 = (v.Path.PositionAt(s) - wp).sqrMagnitude;
                    if (d2 > (pass == 0 ? 30f * 30f : 60f * 60f)) continue;
                    float ds = Mathf.Repeat(s - v.S, v.Path.Length);
                    if (ds < 80f || ds > v.Path.Length - 80f) continue;
                    float score = Mathf.Max(1, p.Weight) * Random.Range(0.5f, 1.5f);
                    if (best == null || score > bestScore) { best = p; bestS = s; bestScore = score; }
                }
                if (best != null)
                {
                    v.Destination = best;
                    v.DestS = bestS;
                    return;
                }
            }
        }

        /// <summary>Course du véhicule vers sa destination : ralentissement à l'approche, arrêt avec feux de détresse
        /// et rangement sur le côté, descente des clients (et montée de ceux qui attendent là), puis choix de la
        /// destination suivante. Le véhicule suit toujours sa boucle : il ne fait jamais demi-tour en limite de carte
        /// pour une destination — il continue sa boucle jusqu'à la destination suivante sur celle-ci.</summary>
        private float ServeDestination(AIVehicle v, float target, float dt)
        {
            if (v.DestArrived)
            {
                // Arrêt à destination : les taxis et bus voient leur Dwell compté par ServeStops ; pour les autres, on compte ici
                if (!v.TakesClients)
                {
                    v.Dwell -= dt;
                    if (v.Dwell <= 0f) { v.Dwelling = false; v.DestArrived = false; AssignDestination(v); }
                }
                else if (v.Dwell <= 0f) { v.DestArrived = false; AssignDestination(v); }
                return 0f;
            }
            if (v.DestS == -1f) { AssignDestination(v); return target; }
            if (v.DestS < 0f) return target; // -2 : aucune destination joignable sur cette boucle
            float ds = Mathf.Repeat(v.DestS - v.S, v.Path.Length);
            if (ds > 60f) return target;
            target = Mathf.Min(target, Mathf.Max(0.6f, (ds - 1.5f) * 0.6f));
            if (ds < 3f)
            {
                target = 0f;
                if (v.Speed < 0.5f)
                {
                    v.Dwell = v.Type == AIVehicleType.BusTransco ? Random.Range(8f, 14f) : Random.Range(4f, 9f);
                    v.Dwelling = true;
                    v.DestArrived = true;
                    v.DestS = -1f; // destination consommée : la suivante est choisie à la fin de l'arrêt
                    if (v.TakesClients && CrowdSystem.Instance != null)
                        CrowdSystem.Instance.Board(v.transform.position, v.Type == AIVehicleType.BusTransco ? Random.Range(3, 7) : (v.Type == AIVehicleType.MotoTaxi ? 1 : Random.Range(1, 4)));
                }
            }
            return target;
        }

        public void Despawn(AIVehicle v)
        {
            if (v == null) return;
            Vehicles.Remove(v);
            Destroy(v.gameObject);
        }

        private float CruiseFor(AIVehicleType t)
        {
            switch (t)
            {
                case AIVehicleType.CamionRemorque: return Random.Range(6f, 8f);
                case AIVehicleType.CamionCiterne: return Random.Range(6f, 8.5f);
                case AIVehicleType.TricycleTaxi: return Random.Range(7f, 9.5f);
                case AIVehicleType.BusTransco: return Random.Range(9f, 11f);
                case AIVehicleType.MotoTaxi: return Random.Range(11f, 14f);
                default: return Random.Range(9.5f, 13f);
            }
        }

        // Emplacements d'apparition (tous les 20 m de chaque boucle), rangés par cases de 60 m
        private struct SpawnSlot { public int Path; public float S; public Vector3 Pos; }
        private readonly Dictionary<long, List<SpawnSlot>> spawnGrid = new Dictionary<long, List<SpawnSlot>>();
        private const float SpawnCell = 60f;
        private int gridPathCount = -1;

        private static long SpawnKey(Vector3 p)
        {
            return ((long)Mathf.FloorToInt(p.x / SpawnCell) << 32) ^ (uint)Mathf.FloorToInt(p.z / SpawnCell);
        }

        private void BuildSpawnGrid()
        {
            spawnGrid.Clear();
            for (int i = 0; i < Paths.Count; i++)
            {
                TrafficPath tp = Paths[i];
                for (float s = 0f; s < tp.Length; s += 20f)
                {
                    Vector3 pos = tp.PositionAt(s);
                    long key = SpawnKey(pos);
                    List<SpawnSlot> l;
                    if (!spawnGrid.TryGetValue(key, out l)) { l = new List<SpawnSlot>(); spawnGrid[key] = l; }
                    l.Add(new SpawnSlot { Path = i, S = s, Pos = pos });
                }
            }
            gridPathCount = Paths.Count;
        }

        /// <summary>Fait apparaître un véhicule sur une rue entre 60 et 300 m du joueur, hors du champ de vision proche.</summary>
        private bool TrySpawnNear(Vector3 pp)
        {
            Camera cam = Camera.main;
            for (int attempt = 0; attempt < 12; attempt++)
            {
                float ang = Random.value * Mathf.PI * 2f;
                float rad = Mathf.Lerp(65f, 330f, Mathf.Sqrt(Random.value));
                Vector3 c = pp + new Vector3(Mathf.Cos(ang) * rad, 0f, Mathf.Sin(ang) * rad);
                List<SpawnSlot> l;
                if (!spawnGrid.TryGetValue(SpawnKey(c), out l) || l.Count == 0) continue;
                SpawnSlot slot = l[Random.Range(0, l.Count)];
                // Les rues goudronnées et les avenues d'abord : c'est là que roule l'essentiel de la circulation
                if (attempt < 9 && !Paths[slot.Path].Major) continue;
                float d2 = (slot.Pos - pp).sqrMagnitude;
                if (Player != null && d2 < 55f * 55f) continue;
                if (cam != null && Player != null && d2 < 130f * 130f)
                {
                    Vector3 to = slot.Pos - cam.transform.position;
                    if (to.sqrMagnitude > 1f && Vector3.Dot(cam.transform.forward, to.normalized) > 0.55f) continue;
                }
                bool ok = true;
                foreach (AIVehicle o in Vehicles)
                    if ((o.transform.position - slot.Pos).sqrMagnitude < 11f * 11f) { ok = false; break; }
                if (!ok) continue;
                AIVehicleType type = RandomType();
                Spawn(type, Paths[slot.Path], slot.S, CruiseFor(type));
                return true;
            }
            return false;
        }

        private static float ApproxLength(AIVehicleType t)
        {
            switch (t)
            {
                case AIVehicleType.MotoTaxi: return 2.1f;
                case AIVehicleType.BusTransco: return 11f;
                case AIVehicleType.CamionRemorque: return 13f;
                case AIVehicleType.CamionCiterne: return 11.5f;
                case AIVehicleType.TricycleTaxi: return 3f;
                case AIVehicleType.Pickup: return 5.4f;
                case AIVehicleType.MinibusJaune:
                case AIVehicleType.MinibusBlanc: return 5.2f;
                default: return 4.5f;
            }
        }

        /// <summary>Embouteillage sur quelques rues goudronnées (à toute heure, plus souvent aux heures de pointe) : une
        /// longue file serrée de minibus et taxis jaunes, motos-taxis, voitures, derrière un bus, un camion ou un minibus
        /// qui avance au pas. Les suivants se collent derrière (distance de sécurité) et klaxonnent.</summary>
        private bool TrySpawnJam(Vector3 pp, out int added, bool test = false)
        {
            added = 0;
            Camera cam = Camera.main;
            for (int attempt = 0; attempt < (test ? 60 : 6); attempt++)
            {
                float ang = Random.value * Mathf.PI * 2f;
                float rad = test ? Mathf.Lerp(45f, 110f, Random.value) : Mathf.Lerp(80f, 230f, Random.value);
                Vector3 c = pp + new Vector3(Mathf.Cos(ang) * rad, 0f, Mathf.Sin(ang) * rad);
                List<SpawnSlot> l;
                if (!spawnGrid.TryGetValue(SpawnKey(c), out l) || l.Count == 0) continue;
                SpawnSlot slot = l[Random.Range(0, l.Count)];
                TrafficPath path = Paths[slot.Path];
                // Seulement sur le goudron et les avenues
                if (path.Length < 200f || !path.Major) continue;
                int n = Random.Range(8, 14);
                AIVehicleType[] types = new AIVehicleType[n];
                float[] ss = new float[n];
                float r0 = Random.value;
                types[0] = r0 < 0.3f ? AIVehicleType.BusTransco : (r0 < 0.42f ? AIVehicleType.CamionRemorque : (r0 < 0.52f ? AIVehicleType.CamionCiterne : AIVehicleType.MinibusJaune));
                ss[0] = slot.S;
                for (int k = 1; k < n; k++)
                {
                    float rk = Random.value;
                    types[k] = rk < 0.38f ? AIVehicleType.MinibusJaune : (rk < 0.6f ? AIVehicleType.TaxiJaune : (rk < 0.78f ? AIVehicleType.MotoTaxi : RandomType()));
                    ss[k] = ss[k - 1] - (ApproxLength(types[k - 1]) + ApproxLength(types[k])) * 0.5f - Random.Range(1.6f, 2.8f);
                }
                bool ok = true;
                for (int k = 0; k < n && ok; k++)
                {
                    Vector3 pos = path.PositionAt(Mathf.Repeat(ss[k], path.Length));
                    float d2 = (pos - pp).sqrMagnitude;
                    if (Player != null && d2 < (test ? 12f * 12f : 60f * 60f)) { ok = false; break; }
                    if (!test && cam != null && Player != null && d2 < 140f * 140f)
                    {
                        Vector3 to = pos - cam.transform.position;
                        if (to.sqrMagnitude > 1f && Vector3.Dot(cam.transform.forward, to.normalized) > 0.5f) { ok = false; break; }
                    }
                    foreach (AIVehicle o in Vehicles)
                        if ((o.transform.position - pos).sqrMagnitude < 10f * 10f) { ok = false; break; }
                }
                if (!ok) continue;
                for (int k = 0; k < n; k++)
                {
                    AIVehicle v = Spawn(types[k], path, Mathf.Repeat(ss[k], path.Length), k == 0 ? Random.Range(1.6f, 3.4f) : CruiseFor(types[k]));
                    v.Speed = k == 0 ? 2f : 1.5f;
                }
                added = n;
                Jams++;
                LastJam = path.PositionAt(Mathf.Repeat(ss[n / 2], path.Length));
                LastJamDir = path.DirectionAt(Mathf.Repeat(ss[n / 2], path.Length));
                return true;
            }
            return false;
        }

        /// <summary>Nombre d'embouteillages créés, milieu et direction du dernier.</summary>
        public int Jams { get; private set; }
        public Vector3 LastJam { get; private set; }
        public Vector3 LastJamDir { get; private set; }

        /// <summary>Essai (photos de contrôle) : crée un embouteillage près du point donné.</summary>
        public bool TestJam(Vector3 pp)
        {
            int added;
            return TrySpawnJam(pp, out added, true);
        }

        private void Update()
        {
            densityTimer -= Time.deltaTime;
            if (densityTimer > 0f || Paths.Count == 0) return;
            densityTimer = 0.4f;
            if (gridPathCount != Paths.Count) BuildSpawnGrid();
            Vector3 pp = Player != null ? Player.transform.position : Vector3.zero;
            int normal = 0;
            AIVehicle far = null;
            Camera mainCam = Camera.main;
            Vector3 eye = mainCam != null ? mainCam.transform.position : pp;
            bool dark = Night.Dark;
            foreach (AIVehicle v in Vehicles)
            {
                if (v == null) continue;
                // Détails (roues, inscriptions, clignotants) près de la caméra seulement ; faisceaux la nuit
                float de = (v.transform.position - eye).sqrMagnitude;
                bool near = de < 85f * 85f;
                if (v.Detail != null && near != v.DetailShown)
                {
                    v.DetailShown = near;
                    foreach (Renderer r in v.Detail) if (r != null) r.enabled = near;
                }
                bool beams = dark && de < 150f * 150f;
                if (v.Beam != null && v.Beam.enabled != beams) v.Beam.enabled = beams;
                if (v.TailGlow != null && v.TailGlow.enabled != beams) v.TailGlow.enabled = beams;
                if (v.Special) continue;
                normal++;
                if (far == null && Player != null && (v.transform.position - pp).sqrMagnitude > 430f * 430f) far = v;
            }
            if (far != null) { Despawn(far); normal--; }
            bool rush = (hour >= 7f && hour < 9.5f) || (hour >= 16f && hour < 19.5f);
            if (normal < targetCount)
            {
                int added;
                if (Random.value < (rush ? 0.4f : 0.14f) && TrySpawnJam(pp, out added)) normal += added;
                // Jusqu'à deux véhicules par passage : la circulation se remplit vite autour du joueur
                for (int k = 0; k < 4 && normal < targetCount; k++)
                    if (TrySpawnNear(pp)) normal++;
            }
            else if (normal > targetCount + (rush ? 9 : 3))
            {
                foreach (AIVehicle v in Vehicles)
                {
                    if (v.Special) continue;
                    if (Player == null || (v.transform.position - pp).sqrMagnitude > 150f * 150f) { Despawn(v); break; }
                }
            }
        }

        private float GapAhead(AIVehicle v)
        {
            float gap = 999f;
            Vector3 pos = v.transform.position, fwd = v.transform.forward, right = v.transform.right;
            for (int i = 0; i < Vehicles.Count; i++)
            {
                AIVehicle o = Vehicles[i];
                if (o == v || o == null || i >= posCache.Count) continue;
                Vector3 d = posCache[i] - pos;
                if (d.x > 34f || d.x < -34f || d.z > 34f || d.z < -34f) continue;
                float ahead = Vector3.Dot(d, fwd);
                if (ahead <= 0f || ahead > 30f) continue;
                if (Mathf.Abs(Vector3.Dot(d, right)) > 2.3f) continue;
                gap = Mathf.Min(gap, ahead - (v.Length + o.Length) * 0.5f);
            }
            if (Player != null)
            {
                Vector3 d = Player.transform.position - pos;
                float ahead = Vector3.Dot(d, fwd);
                if (ahead > 0f && ahead < 30f && Mathf.Abs(Vector3.Dot(d, right)) < 2.4f)
                    gap = Mathf.Min(gap, ahead - (v.Length + 2f) * 0.5f);
            }
            return gap;
        }

        private readonly List<Vector3> posCache = new List<Vector3>();

        /// <summary>Taxi, minibus, bus, moto-taxi : s'arrête à l'arrêt, feux de détresse, des clients montent et descendent.</summary>
        private float ServeStops(AIVehicle v, float target, float dt)
        {
            if (v.Dwell > 0f)
            {
                v.Dwell -= dt;
                if (v.Dwell <= 0f) { v.Dwelling = false; v.StopCooldown = Random.Range(25f, 60f); v.ServiceTarget = -1f; }
                return 0f;
            }
            if (v.StopCooldown > 0f) { v.StopCooldown -= dt; return target; }
            if (v.Path.Service == null) v.Path.FindService();
            List<float> stops = v.Path.Service;
            for (int k = 0; k < stops.Count; k++)
            {
                float ds = Mathf.Repeat(stops[k] - v.S, v.Path.Length);
                if (ds > 34f) continue;
                if (v.ServiceTarget != stops[k])
                {
                    v.ServiceTarget = stops[k];
                    float chance = v.Type == AIVehicleType.BusTransco ? 0.9f : (v.Type == AIVehicleType.MinibusJaune || v.Type == AIVehicleType.MinibusBlanc ? 0.8f :
                                   (v.Type == AIVehicleType.MotoTaxi ? 0.4f : 0.55f));
                    v.WillStop = Random.value < chance;
                }
                if (!v.WillStop) continue;
                target = Mathf.Min(target, Mathf.Max(0.6f, (ds - 1.5f) * 0.6f));
                if (ds < 3f)
                {
                    target = 0f;
                    if (v.Speed < 0.5f)
                    {
                        v.Dwell = v.Type == AIVehicleType.BusTransco ? Random.Range(8f, 14f) : Random.Range(4f, 9f);
                        v.Dwelling = true;
                        v.WillStop = false;
                        if (CrowdSystem.Instance != null)
                            CrowdSystem.Instance.Board(v.transform.position, v.Type == AIVehicleType.BusTransco ? Random.Range(3, 7) : (v.Type == AIVehicleType.MotoTaxi ? 1 : Random.Range(1, 4)));
                    }
                }
                return target;
            }
            return target;
        }

        private void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;
            posCache.Clear();
            for (int i = 0; i < Vehicles.Count; i++) posCache.Add(Vehicles[i] != null ? Vehicles[i].transform.position : new Vector3(1e6f, 0f, 1e6f));
            for (int i = Vehicles.Count - 1; i >= 0; i--)
            {
                AIVehicle v = Vehicles[i];
                if (v == null) { Vehicles.RemoveAt(i); if (i < posCache.Count) posCache.RemoveAt(i); continue; }
                if (v.Pursuing && v.PursuitTarget != null) { Pursue(v, dt); continue; }
                if (v.Path == null) continue;

                if (!v.Special && !v.BrokenDown && Random.value < dt / 900f)
                {
                    v.BrokenDown = true;
                    v.BreakdownTimer = Random.Range(25f, 60f);
                }
                float target = Mathf.Min(v.Cruise, Roadworks.SpeedLimit(v.transform.position));
                if (v.BrokenDown)
                {
                    v.BreakdownTimer -= dt;
                    target = 0f;
                    if (v.BreakdownTimer <= 0f) v.BrokenDown = false;
                }
                float gap = GapAhead(v);
                if (gap < 28f) target = Mathf.Min(target, Mathf.Max(0f, (gap - 3f) * 0.7f));
                if (!v.IgnoreLights && v.Path.Light != null)
                {
                    for (int k = 0; k < v.Path.StopS.Count; k++)
                    {
                        float ds = Mathf.Repeat(v.Path.StopS[k] - v.S, v.Path.Length);
                        if (ds > 32f) continue;
                        LightColor c = v.Path.Light.ColorFor(v.Path.StopAxes[k]);
                        bool mustStop = c == LightColor.Rouge || (c == LightColor.Orange && ds > 8f);
                        if (mustStop) target = Mathf.Min(target, Mathf.Max(0f, (ds - v.Length * 0.5f - 1.5f) * 0.6f));
                    }
                }
                bool stopping = false;
                if (!v.Special && !v.BrokenDown && v.TakesClients)
                {
                    float before = target;
                    target = ServeStops(v, target, dt);
                    stopping = v.Dwelling || (v.WillStop && target < before);
                }
                if (!v.Special && !v.BrokenDown)
                {
                    float beforeD = target;
                    target = ServeDestination(v, target, dt);
                    stopping = stopping || v.DestArrived || target < beforeD;
                }
                // Le véhicule se range sur le côté droit pendant l'arrêt : les autres peuvent passer
                v.Side = Mathf.MoveTowards(v.Side, stopping ? 2.6f : 0f, dt * 1.6f);
                bool braking = target < v.Speed - 0.3f;
                v.Speed = Mathf.MoveTowards(v.Speed, target, (braking ? 6f : 2.2f) * dt);
                v.S += v.Speed * dt;
                Vector3 pathDir = v.Path.DirectionAt(v.S);
                Vector3 pos = v.Path.PositionAt(v.S);
                if (v.Side > 0.01f) pos += new Vector3(pathDir.z, 0f, -pathDir.x) * v.Side;
                Quaternion rot = Quaternion.Slerp(v.transform.rotation, Quaternion.LookRotation(pathDir), dt * 6f);
                if (v.Rb != null) { v.Rb.MovePosition(pos); v.Rb.MoveRotation(rot); }
                else v.transform.SetPositionAndRotation(pos, rot);
                v.UpdateVisuals(braking || v.Speed < 0.1f, dt);

                // Klaxon quand on est bloqué (embouteillage, véhicule en panne, joueur arrêté devant)
                v.BlockedTime = gap < 6f && v.Speed < 0.5f && !v.BrokenDown ? v.BlockedTime + dt : 0f;
                v.HonkCooldown -= dt;
                if (v.BlockedTime > 4f && v.HonkCooldown <= 0f)
                {
                    v.HonkCooldown = Random.Range(4f, 9f);
                    if (Player != null && (Player.transform.position - v.transform.position).sqrMagnitude < 60f * 60f)
                        AmbientAudio.HonkAt(v.transform.position, v.Type == AIVehicleType.BusTransco || v.Type == AIVehicleType.CamionRemorque || v.Type == AIVehicleType.CamionCiterne);
                }
            }
            for (int i = 0; i < Walkers.Count; i++)
            {
                Walker w = Walkers[i];
                if (w == null || w.Path == null) continue;
                w.S += w.Speed * dt;
                w.transform.position = w.Path.PositionAt(w.S);
                w.transform.rotation = Quaternion.LookRotation(w.Path.DirectionAt(w.S));
            }
        }

        private void Pursue(AIVehicle v, float dt)
        {
            Vector3 to = v.PursuitTarget.position - v.transform.position;
            to.y = 0f;
            float dist = to.magnitude;
            Vector3 fwd = v.transform.forward;
            Vector3 desired = dist > 0.1f ? to / dist : fwd;
            Vector3 newFwd = Vector3.RotateTowards(fwd, desired, Mathf.Deg2Rad * 80f * dt, 0f);
            float target = dist < 10f ? 4f : Mathf.Min(19f, 6f + dist * 0.3f);
            v.Speed = Mathf.MoveTowards(v.Speed, target, 5f * dt);
            Vector3 pos = v.transform.position + newFwd * v.Speed * dt;
            pos.y = 0f;
            Quaternion rot = Quaternion.LookRotation(newFwd);
            if (v.Rb != null) { v.Rb.MovePosition(pos); v.Rb.MoveRotation(rot); }
            else v.transform.SetPositionAndRotation(pos, rot);
            v.UpdateVisuals(false, dt);
        }
    }
}
