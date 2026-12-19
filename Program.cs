using System.Xml.Linq;

namespace SecondBot.Client {

    public class Program {

        public static int myAppCount = 0;
        public static List<MyApplication> apps = new List<MyApplication>();

        static void Main(string[] args) {
            if (args.Contains("--setup")) { SetupWizard.Run(); return; }
            if (args.Contains("--version")) { Console.WriteLine("2ndbot " + AppVersion.Version); return; }
            if (!File.Exists(Constants.SETTING_XML_FILENAME)) {
                Console.WriteLine(".settings.xml がありません。./2ndbot --setup で作れます。");
                return;
            }
            Console.WriteLine("2ndBot Start");

            Console.CancelKeyPress += Console_CancelKeyPress;

            try {
                XElement xml = XElement.Load(Constants.SETTING_XML_FILENAME);
                IEnumerable<XElement> bots = from item in xml.Elements("bot") select item;
                int botNums = bots.Count<XElement>();
                Console.WriteLine("Bots:" + botNums);
                foreach(XElement bot in bots) {
                    String? fistname = bot.Element("firstname")?.Value;
                    String? lastname = bot.Element("lastname")?.Value;
                    String? password = bot.Element("password")?.Value;
                    String? start = bot.Element("start")?.Value;
                    IEnumerable<XElement> nicknameElement = from item in bot.Elements("nickname") select item;
                    List<string> nicknames = new List<string>();
                    foreach(XElement nickname in nicknameElement) {
                        nicknames.Add(nickname.Value.ToLower());
                    }
                    String? home = bot.Element("home")?.Value;
                    String? bed = bot.Element("bed")?.Value;
                    String? mebo_apikey = bot.Element("mebo_apikey")?.Value;
                    String? mebo_agent_id = bot.Element("mebo_agent_id")?.Value;
                    String? openai_apikey = bot.Element("openai_apikey")?.Value;
                    String? gemini_apikey = bot.Element("gemini_apikey")?.Value;
                    String? gemini_model = bot.Element("gemini_model")?.Value;
                    String? script = bot.Element("script")?.Value;
                    String? active_group = bot.Element("active_group")?.Value;
                    String? owner = bot.Element("owner")?.Value;
                    String? data_dir = bot.Element("data_dir")?.Value;
                    String? first_person = bot.Element("first_person")?.Value;
                    if (fistname == null || fistname.Length == 0
                        || lastname == null || lastname.Length == 0
                        || password == null || password.Length == 0
                        || nicknames.Count == 0
                        || owner == null || owner.Length == 0
                        ) {
                        Console.WriteLine("Required fields are not set(fistname,lastname,password,nickname,owner in .settings.xml)");
                        Environment.Exit(0);
                        return;
                    }
                    if (start == null) start = "last";

                    Console.WriteLine(fistname + " " + lastname + " " + nicknames[0] +" ...starting");
                    apps.Add(new MyApplication(fistname, lastname, password, start, nicknames, home, bed, mebo_apikey, mebo_agent_id, openai_apikey, gemini_apikey, gemini_model, script, active_group, owner, data_dir, first_person));
                    // アプリケーション数が0になったら終了する
                    myAppCount += 1;
                }
            } catch(Exception e) {
                Console.WriteLine(e.Message);
                Environment.Exit(0);
            }

            // 一旦終了させない
            using (ManualResetEvent manualResetEvent = new ManualResetEvent(false))
            {
                manualResetEvent.WaitOne();
            }
        }

        static void Console_CancelKeyPress(Object? sender, ConsoleCancelEventArgs e) {
            Console.WriteLine("Ctrl+C");
            foreach(var app in apps) {
                try {
                    app.exitApp();
                } catch (Exception ex) {
                    Console.WriteLine(ex.Message);
                }
            }
            e.Cancel = true;
        }
    }
}