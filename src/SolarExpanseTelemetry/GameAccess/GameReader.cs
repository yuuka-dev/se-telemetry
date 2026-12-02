using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using SolarExpanseTelemetry.Telemetry;

namespace SolarExpanseTelemetry.GameAccess
{
    /// <summary>
    /// ゲーム側のオブジェクトからテレメトリを読み取る．
    ///
    /// ゲームの型はコンパイル時に参照せず，すべて名前から解決する．
    /// ベータ更新で型やメンバーが消えても，プラグイン全体が読み込み失敗にならず，
    /// 読めない項目だけが null になるようにするため．
    /// 取得元の一覧は docs/dll-analysis.md を参照．
    ///
    /// Unity のオブジェクトに触るので，読み取りは必ずメインスレッドから呼ぶこと．
    /// </summary>
    internal sealed class GameReader
    {
        private const string GameAssemblyName = "Assembly-CSharp";

        private readonly Action<string> _warn;
        private readonly List<string> _missing = new List<string>();
        private readonly HashSet<string> _warned = new HashSet<string>();

        // Manager.TimeController
        private readonly FieldInfo _nextMonthField;
        private readonly PropertyInfo _currentTime;
        private AccessTools.FieldRef<object, DateTime> _nextMonthRef;

        // Manager.ObjectInfoManager / Manager.GameManager
        private readonly PropertyInfo _objectInfoManagerInstance;
        private readonly FieldInfo _allObjectInfos;
        private readonly PropertyInfo _gameManagerInstance;
        private readonly PropertyInfo _player;

        // Game.Info.ObjectInfo
        private readonly FieldInfo _bodyId;
        private readonly FieldInfo _bodyType;
        private readonly PropertyInfo _bodyName;
        private readonly PropertyInfo _bodyCompanyData;

        // Game.ObjectInfoDataScripts.ObjectInfoData
        private readonly FieldInfo _dataCompany;
        private readonly PropertyInfo _dataStock;
        private readonly PropertyInfo _dataCrew;
        private readonly PropertyInfo _dataFacilities;
        private readonly PropertyInfo _dataEnergyProduction;
        private readonly PropertyInfo _dataEnergyConsumption;
        private readonly PropertyInfo _dataEnergyStored;
        private readonly PropertyInfo _dataEnergyCapacity;

        // RowResourcesData / ResourceDefinition
        private readonly PropertyInfo _rowResource;
        private readonly PropertyInfo _rowValue;
        private readonly PropertyInfo _resourceId;

        // Language.LEManager
        private readonly PropertyInfo _languageManagerInstance;
        private readonly PropertyInfo _currentLanguage;
        private readonly MethodInfo _translate;

        // 建設費の支払いと払い戻し（ObjectInfoData の ResourcePrice 版）
        private readonly List<MethodInfo> _oneOffMethods = new List<MethodInfo>();

        /// <summary>在庫を変える呼び出しの前に控えた，持ち主と行と量．</summary>
        private sealed class StockBefore
        {
            public object Owner;
            public object[] Rows;
            public double?[] Values;
        }

        /// <param name="warn">警告の通知先．同じ内容は 1 回しか通知しない．</param>
        public GameReader(Action<string> warn)
        {
            _warn = warn;

            Type timeController = FindType("Manager.TimeController");
            PeriodicEventsMethod = FindMethod(timeController, "DoThePeriodicEvents", Type.EmptyTypes);
            _nextMonthField = FindField(timeController, "nextMonth");
            _currentTime = FindProperty(timeController, "CurrentTime");

            Type objectInfoManager = FindType("Manager.ObjectInfoManager");
            _objectInfoManagerInstance = FindProperty(objectInfoManager, "Instance");
            _allObjectInfos = FindField(objectInfoManager, "allObjectInfos");

            Type gameManager = FindType("Manager.GameManager");
            _gameManagerInstance = FindProperty(gameManager, "Instance");
            _player = FindProperty(gameManager, "Player");

            Type objectInfo = FindType("Game.Info.ObjectInfo");
            _bodyId = FindField(objectInfo, "id");
            _bodyType = FindField(objectInfo, "objectTypes");
            _bodyName = FindProperty(objectInfo, "ObjectName");
            _bodyCompanyData = FindProperty(objectInfo, "ObjectsInfoData");

            Type objectInfoData = FindType("Game.ObjectInfoDataScripts.ObjectInfoData");
            _dataCompany = FindField(objectInfoData, "company");
            _dataStock = FindProperty(objectInfoData, "ListRowResourcesData");
            _dataCrew = FindProperty(objectInfoData, "CurrentCrew");
            _dataFacilities = FindProperty(objectInfoData, "ListFacility");
            _dataEnergyProduction = FindProperty(objectInfoData, "EnergyProduction");
            _dataEnergyConsumption = FindProperty(objectInfoData, "EnergyConsumptionMax");
            _dataEnergyStored = FindProperty(objectInfoData, "EnergyInBattery");
            _dataEnergyCapacity = FindProperty(objectInfoData, "EnergyMaxCapacityBattery");

            Type row = FindType("Game.UI.Windows.Elements.ObjectInfoElements.RowResourcesData");
            _rowResource = FindProperty(row, "ResourcesType");
            _rowValue = FindProperty(row, "Value");

            Type resourceDefinition = FindType("ScriptableObjectScripts.ResourceDefinition");
            _resourceId = FindProperty(resourceDefinition, "ID");

            Type languageManager = FindType("Language.LEManager");
            _languageManagerInstance = FindProperty(languageManager, "Instance");
            _currentLanguage = FindProperty(languageManager, "CurrentLocSet");
            _translate = FindMethod(languageManager, "Get", new[] { typeof(string), typeof(string) });

            // 建設費（施設・宇宙船など）の支払いと払い戻しだけが，ResourcePrice を受け取る版を通る．
            // 毎日・毎月続く生産や消費は別のメソッドを通る（docs/dll-analysis.md の 8 節）
            Type resourcePrice = FindType("Game.UI.Windows.Elements.SpaceCraftConstructElements.ResourcePrice");
            if (resourcePrice != null)
            {
                AddOneOffMethod(FindMethod(objectInfoData, "RemoveResource", new[] { resourcePrice }));
                AddOneOffMethod(FindMethod(objectInfoData, "AddResources", new[] { resourcePrice }));
            }

            _nextMonthRef = CreateNextMonthRef();
        }

        private void AddOneOffMethod(MethodInfo method)
        {
            if (method != null)
            {
                _oneOffMethods.Add(method);
            }
        }

        /// <summary>一時的な出入りを数えるためにフックするメソッドの数（すべて見つかった場合）．</summary>
        public const int OneOffMethodCount = 2;

        /// <summary>建設費の支払いと払い戻しのメソッド．見つかったものだけが入る．</summary>
        public IList<MethodInfo> OneOffMethods
        {
            get { return _oneOffMethods; }
        }

        /// <summary>解決できなかった型・メンバーの名前．空ならすべて見つかっている．</summary>
        public IList<string> MissingMembers
        {
            get { return _missing; }
        }

        /// <summary>月次 Tick の発火元（TimeController.DoThePeriodicEvents）．見つからなければ null．</summary>
        public MethodInfo PeriodicEventsMethod { get; }

        /// <summary>月次 Tick にフックするのに必要なものがそろっているか．</summary>
        public bool CanHookMonthTick
        {
            get { return PeriodicEventsMethod != null && _nextMonthField != null; }
        }

        /// <summary>
        /// TimeController が持つ「次の月境界」を読む．月の処理が走るとこの値が 1 か月進む．
        /// FixedUpdate のたびに呼ばれるので，例外は外に出さない．
        /// </summary>
        public DateTime ReadNextMonth(object timeController)
        {
            if (timeController == null)
            {
                return default(DateTime);
            }

            AccessTools.FieldRef<object, DateTime> fieldRef = _nextMonthRef;
            if (fieldRef != null)
            {
                try
                {
                    return fieldRef(timeController);
                }
                catch (Exception ex)
                {
                    // 高速な読み取りが使えない環境だった．以後は通常のリフレクションに切り替える
                    _nextMonthRef = null;
                    WarnOnce("nextMonthRef", "nextMonth の高速読み取りに失敗したため，通常のリフレクションに切り替えます: " + ex.Message);
                }
            }

            try
            {
                return (DateTime)_nextMonthField.GetValue(timeController);
            }
            catch (Exception ex)
            {
                WarnOnce("nextMonth", "TimeController.nextMonth を読めませんでした: " + ex.Message);
                return default(DateTime);
            }
        }

        /// <summary>
        /// 在庫を変える呼び出しの直前に，その天体の在庫の行と量を控える．
        /// 戻り値はそのまま <see cref="RecordStockChanges"/> に渡す．控えられなければ null．
        /// </summary>
        /// <param name="objectInfoData">ゲームの ObjectInfoData．</param>
        public object CaptureStock(object objectInfoData)
        {
            var rows = GetProperty(_dataStock, objectInfoData) as IList;
            if (rows == null || rows.Count == 0)
            {
                return null;
            }
            var before = new StockBefore
            {
                Owner = objectInfoData,
                Rows = new object[rows.Count],
                Values = new double?[rows.Count],
            };
            for (int i = 0; i < rows.Count; i++)
            {
                object row = rows[i];
                before.Rows[i] = row;
                before.Values[i] = row != null ? ToDouble(GetProperty(_rowValue, row)) : null;
            }
            return before;
        }

        /// <summary>
        /// <see cref="CaptureStock"/> で控えた量と今の量を比べ，変わったぶんを一時的な出入りとして台帳に足す．
        /// 引数の中身（何をいくら払うか）ではなく実際の変化を見るので，
        /// 在庫が足りずに払えなかった呼び出しは自然に数えない．
        /// </summary>
        public void RecordStockChanges(object captured, OneOffLedger ledger)
        {
            var before = captured as StockBefore;
            if (before == null || ledger == null)
            {
                return;
            }
            for (int i = 0; i < before.Rows.Length; i++)
            {
                object row = before.Rows[i];
                if (row == null || !before.Values[i].HasValue)
                {
                    continue;
                }
                double? after = ToDouble(GetProperty(_rowValue, row));
                if (!after.HasValue || after.Value == before.Values[i].Value)
                {
                    continue;
                }
                // 台帳は行ではなく「持ち主と資源 ID」で引く．変わった行だけ ID を調べる
                ledger.Record(before.Owner, ReadResourceId(row), after.Value - before.Values[i].Value);
            }
        }

        /// <summary>在庫の行の資源 ID．読めなければ null．</summary>
        private string ReadResourceId(object row)
        {
            object resource = GetProperty(_rowResource, row);
            return IsAlive(resource) ? GetProperty(_resourceId, resource) as string : null;
        }

        /// <summary>
        /// 現在のテレメトリを読み取る．前回値・通し番号は入れない（SnapshotHistory が埋める）．
        /// ゲームがまだロードされていないときは，天体が空のスナップショットを返す．
        /// </summary>
        /// <param name="oneOff">一時的な出入りの台帳．追跡していないときは null（JSON の oneOff も null になる）．</param>
        public TelemetrySnapshot Read(object timeController, OneOffLedger oneOff)
        {
            var snapshot = new TelemetrySnapshot();

            object now = GetProperty(_currentTime, timeController);
            if (now is DateTime)
            {
                snapshot.GameDate = (DateTime)now;
            }

            object languageManager = GetStaticProperty(_languageManagerInstance);
            snapshot.Language = IsAlive(languageManager) ? GetProperty(_currentLanguage, languageManager) as string : null;

            object player = GetProperty(_player, GetStaticProperty(_gameManagerInstance));
            var bodies = GetField(_allObjectInfos, GetStaticProperty(_objectInfoManagerInstance)) as IEnumerable;
            if (!IsAlive(player) || bodies == null)
            {
                return snapshot;
            }

            var nameCache = new Dictionary<string, string>();
            foreach (object objectInfo in bodies)
            {
                if (!IsAlive(objectInfo))
                {
                    continue;
                }
                try
                {
                    BodySnapshot body = ReadBody(objectInfo, player, nameCache, oneOff);
                    if (body != null)
                    {
                        snapshot.Bodies.Add(body);
                    }
                }
                catch (Exception ex)
                {
                    // 1 つの天体で失敗しても，ほかの天体は出す
                    WarnOnce("body", "天体の読み取りに失敗しました: " + ex.Message);
                }
            }
            return snapshot;
        }

        private BodySnapshot ReadBody(object objectInfo, object player, Dictionary<string, string> nameCache, OneOffLedger oneOff)
        {
            object data = FindPlayerData(objectInfo, player);
            if (data == null)
            {
                return null;
            }

            long? crew = ToLong(GetProperty(_dataCrew, data));
            var facilities = GetProperty(_dataFacilities, data) as ICollection;
            bool hasStock;
            List<ResourceAmount> stock = ReadStock(data, nameCache, oneOff, out hasStock);

            // 拠点も人も在庫も無い天体は，プレイヤーにとって意味が無いので出さない
            bool hasFacility = facilities != null && facilities.Count > 0;
            bool hasCrew = crew.HasValue && crew.Value > 0;
            if (!hasFacility && !hasCrew && !hasStock)
            {
                return null;
            }

            string name = GetProperty(_bodyName, objectInfo) as string;
            if (string.IsNullOrEmpty(name))
            {
                name = "?";
            }

            long? id = ToLong(GetField(_bodyId, objectInfo));
            object type = GetField(_bodyType, objectInfo);

            return new BodySnapshot
            {
                // ID が未割り当て（負）の天体は，名前で代用する
                Id = id.HasValue && id.Value >= 0 ? id.Value.ToString(CultureInfo.InvariantCulture) : "name:" + name,
                Name = name,
                Type = type != null ? type.ToString() : null,
                Population = crew,
                Power = new PowerSnapshot
                {
                    Production = ToDouble(GetProperty(_dataEnergyProduction, data)),
                    Consumption = ToDouble(GetProperty(_dataEnergyConsumption, data)),
                    Stored = ToDouble(GetProperty(_dataEnergyStored, data)),
                    Capacity = ToDouble(GetProperty(_dataEnergyCapacity, data)),
                },
                Stock = stock,
            };
        }

        /// <summary>天体が持つ会社ごとのデータから，プレイヤーのものを探す．</summary>
        private object FindPlayerData(object objectInfo, object player)
        {
            var all = GetProperty(_bodyCompanyData, objectInfo) as IEnumerable;
            if (all == null)
            {
                return null;
            }
            foreach (object data in all)
            {
                if (data != null && ReferenceEquals(GetField(_dataCompany, data), player))
                {
                    return data;
                }
            }
            return null;
        }

        /// <summary>
        /// 会社の資源在庫を読む．量がゼロの資源もそのまま返す（省くかどうかは SnapshotHistory が前回値を見て決める）．
        /// </summary>
        private List<ResourceAmount> ReadStock(object data, Dictionary<string, string> nameCache, OneOffLedger oneOff, out bool hasStock)
        {
            hasStock = false;
            var result = new List<ResourceAmount>();
            var rows = GetProperty(_dataStock, data) as IEnumerable;
            if (rows == null)
            {
                return result;
            }

            foreach (object row in rows)
            {
                if (row == null)
                {
                    continue;
                }
                object resource = GetProperty(_rowResource, row);
                if (!IsAlive(resource))
                {
                    continue;
                }
                string id = GetProperty(_resourceId, resource) as string;
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }

                // 読み取れなかったときは null のまま渡す（ゼロにすると本当のゼロと区別できない）
                double? value = ToDouble(GetProperty(_rowValue, row));
                result.Add(new ResourceAmount
                {
                    Id = id,
                    Name = Translate(id, nameCache),
                    Value = value,
                    // 追跡していないときは「一時的な出入りは無かった」と言い切れないので null にする
                    OneOff = oneOff != null ? oneOff.Get(data, id) : (double?)null,
                });
            }

            // 人口と蓄電量は専用の欄で出しているので，在庫からは外す．
            // 在庫の有無は外したあとで判定する（人だけ・電力だけの天体を「在庫あり」にしない）
            StockFilter.RemoveExcluded(result);
            hasStock = result.Exists(resource => resource.Value.HasValue && resource.Value.Value != 0.0);
            return result;
        }

        /// <summary>資源 ID をゲームの表示言語での名前にする．翻訳できなければ ID をそのまま返す．</summary>
        private string Translate(string id, Dictionary<string, string> cache)
        {
            string name;
            if (cache.TryGetValue(id, out name))
            {
                return name;
            }

            name = null;
            if (_translate != null)
            {
                try
                {
                    name = _translate.Invoke(null, new object[] { id, null }) as string;
                }
                catch (Exception ex)
                {
                    WarnOnce("translate", "資源名の翻訳に失敗しました．ID をそのまま表示します: " + Describe(ex));
                }
            }
            if (string.IsNullOrEmpty(name))
            {
                name = id;
            }
            cache[id] = name;
            return name;
        }

        // ---- 型・メンバーの解決（見つからなければ null を返し，名前を記録する） ----

        private Type FindType(string fullName)
        {
            Type type = null;
            try
            {
                // アセンブリ名を付けて探すと，まだ読み込まれていなくてもここで読み込まれる
                type = Type.GetType(fullName + ", " + GameAssemblyName, false);
            }
            catch (Exception)
            {
                // 見つからない場合は下の AccessTools に任せる
            }
            if (type == null)
            {
                type = AccessTools.TypeByName(fullName);
            }
            if (type == null)
            {
                _missing.Add(fullName);
            }
            return type;
        }

        private FieldInfo FindField(Type type, string name)
        {
            if (type == null)
            {
                return null;
            }
            FieldInfo field = AccessTools.Field(type, name);
            if (field == null)
            {
                _missing.Add(type.Name + "." + name);
            }
            return field;
        }

        private PropertyInfo FindProperty(Type type, string name)
        {
            if (type == null)
            {
                return null;
            }
            PropertyInfo property = AccessTools.Property(type, name);
            if (property == null)
            {
                _missing.Add(type.Name + "." + name);
            }
            return property;
        }

        private MethodInfo FindMethod(Type type, string name, Type[] parameters)
        {
            if (type == null)
            {
                return null;
            }
            MethodInfo method = null;
            try
            {
                method = AccessTools.Method(type, name, parameters);
            }
            catch (Exception)
            {
                // 同名のメソッドが複数あって決められない場合など．見つからなかった扱いにする
            }
            if (method == null)
            {
                _missing.Add(type.Name + "." + name + "()");
            }
            return method;
        }

        private AccessTools.FieldRef<object, DateTime> CreateNextMonthRef()
        {
            if (_nextMonthField == null || _nextMonthField.FieldType != typeof(DateTime))
            {
                return null;
            }
            try
            {
                // FixedUpdate のたびに読むので，ボックス化が起きない読み取り方を使う
                return AccessTools.FieldRefAccess<object, DateTime>(_nextMonthField);
            }
            catch (Exception)
            {
                // 作れなくても ReadNextMonth が通常のリフレクションで読む
                return null;
            }
        }

        // ---- 値の読み取り（失敗しても例外を出さず null を返す） ----

        private object GetStaticProperty(PropertyInfo property)
        {
            if (property == null)
            {
                return null;
            }
            try
            {
                return property.GetValue(null, null);
            }
            catch (Exception ex)
            {
                WarnReadFailure(property, ex);
                return null;
            }
        }

        private object GetProperty(PropertyInfo property, object target)
        {
            if (property == null || target == null)
            {
                return null;
            }
            try
            {
                return property.GetValue(target, null);
            }
            catch (Exception ex)
            {
                WarnReadFailure(property, ex);
                return null;
            }
        }

        private object GetField(FieldInfo field, object target)
        {
            if (field == null || target == null)
            {
                return null;
            }
            try
            {
                return field.GetValue(target);
            }
            catch (Exception ex)
            {
                WarnReadFailure(field, ex);
                return null;
            }
        }

        /// <summary>
        /// null でも破棄済みでもないか．
        /// Unity のオブジェクトは破棄されたあとも参照が残るので，Unity 側の等値比較で確かめる．
        /// </summary>
        private static bool IsAlive(object value)
        {
            if (value == null)
            {
                return false;
            }
            var unityObject = value as UnityEngine.Object;
            return ReferenceEquals(unityObject, null) || unityObject != null;
        }

        private static double? ToDouble(object value)
        {
            if (value == null)
            {
                return null;
            }
            try
            {
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static long? ToLong(object value)
        {
            if (value == null)
            {
                return null;
            }
            try
            {
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>読み取りの失敗を，メンバーごとに 1 回だけ警告する．</summary>
        private void WarnReadFailure(MemberInfo member, Exception ex)
        {
            string label = (member.DeclaringType != null ? member.DeclaringType.Name : "?") + "." + member.Name;
            WarnOnce(label, label + " を読めませんでした: " + Describe(ex));
        }

        /// <summary>リフレクション経由の例外は包まれているので，中身のメッセージを取り出す．</summary>
        private static string Describe(Exception ex)
        {
            Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            return inner.GetType().Name + ": " + inner.Message;
        }

        private void WarnOnce(string key, string message)
        {
            if (_warn != null && _warned.Add(key))
            {
                _warn(message);
            }
        }
    }
}
