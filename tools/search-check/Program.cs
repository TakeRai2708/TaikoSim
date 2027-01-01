using TakeTaikoSimulator.Charts;
int passed=0;
void Check(bool result,string name) { if(!result) throw new Exception(name); passed++; }
var song=new SongEntry { Title="ＡＢＣ",Subtitle="Artist",RelativeFolder="曲",Courses=new(){(CourseType.Easy,3),(CourseType.Oni,10),(CourseType.Edit,9)} };
var category=new SongCategory {Title="曲フォルダ",Genre="アニメ"};
bool Match(string text="",CourseType? course=null,int? stars=null,string? genre=null)=>SongSearch.MatchesFilters(song,category,SongSearch.Normalize(text),course,stars,genre);
Check(Match(),"条件なし");Check(Match("abc"),"全半角検索");Check(Match("Artist"),"アーティスト検索");Check(Match("曲"),"フォルダ検索");
Check(!Match("missing"),"文字不一致");Check(Match(course:CourseType.Oni),"難易度だけ");Check(Match(stars:9),"星だけ");Check(Match(genre:"アニメ"),"ジャンルだけ");
Check(Match(course:CourseType.Oni,stars:10),"同じ譜面で両条件一致");Check(!Match(course:CourseType.Oni,stars:3),"別譜面の星を混ぜない");
Check(!Match(course:CourseType.Normal),"存在しない難易度");Check(!Match(stars:8),"存在しない星");Check(!Match(genre:"J-POP"),"違うジャンル");
Check(Match("abc",CourseType.Edit,9,"アニメ"),"全条件");Check(!Match("abc",CourseType.Edit,10,"アニメ"),"裏を表と区別");
var loose=new SongCategory {Title="その他"};Check(SongSearch.MatchesFilters(song,loose,"",genre:"その他"),"ジャンル未設定ならカテゴリ名");
var empty=new SongEntry();Check(SongSearch.MatchesFilters(empty,loose,""),"条件なしは難易度なしも維持");Check(!SongSearch.MatchesFilters(empty,loose,"",stars:0),"星ゼロを条件なしと区別");
var zero=new SongEntry {Courses=new(){(CourseType.Easy,0)}};Check(SongSearch.MatchesFilters(zero,loose,"",stars:0),"星ゼロ指定");
var spaced=new SongEntry {Title="Angel  Dream",Subtitle="さいたま　２０００",RelativeFolder="08 ナムコ"};
bool Spaced(string text)=>SongSearch.MatchesFilters(spaced,loose,SongSearch.Normalize(text));
Check(Spaced("angeldream"),"曲名のスペースを無視");Check(Spaced("angel dream"),"スペースの数が違っても一致");Check(Spaced(" An gel　Dream "),"入力のスペース（全角も）を無視");
Check(Spaced("さいたま2000"),"全角スペースを無視");Check(Spaced("　 "),"スペースだけなら条件なし");Check(!Spaced("dreamさい"),"曲名とサブタイトルをつないで一致させない");
var dots=new SongEntry {Title="ス・マ・イ・ル"};bool Dots(string text)=>SongSearch.MatchesFilters(dots,loose,SongSearch.Normalize(text));
Check(Dots("スマイル")&&Dots("ス・マ・イ・ル")&&Dots("す·ま"),"「・」があってもなくても一致");Check(!Dots("スイル"),"「・」のほかは飛ばさない");
// 「ランダムにえらぶ」の条件（1/2）。song は かんたん★3・おに★10・裏★9
RandomFilter F(int course,int low,int high)=>RandomFilter.From(course,low,high);
const int Easy=(int)CourseType.Easy,Oni=(int)CourseType.Oni,Ura=(int)CourseType.Edit;
Check(RandomFilter.All==F(-1,1,10)&&RandomFilter.All.Fits(song.Courses)&&RandomFilter.All.Pick(song.Courses,CourseType.Easy)==null,"ランダム：条件なしは、ふだんどおり");
Check(F(Oni,8,10).Fits(song.Courses)&&!F(Oni,1,9).Fits(song.Courses),"ランダム：難易度と★を同じ譜面で見る");
Check(F(-1,3,3).Pick(song.Courses,CourseType.Oni)==CourseType.Easy,"ランダム：★に合う難易度へカーソル");
Check(F(-1,9,10).Pick(song.Courses,CourseType.Oni)==CourseType.Oni&&F(-1,9,10).Pick(song.Courses,CourseType.Easy)==CourseType.Edit,"ランダム：合うものが2つなら、前に遊んだ方・無ければ上");
Check(F(Ura,1,10).Pick(song.Courses,CourseType.Oni)==CourseType.Edit&&!F(-1,4,8).Fits(song.Courses),"ランダム：裏だけ・合う曲なし");
Check(F(Oni,10,10).Fits(CourseType.Oni,12)&&!F(Oni,1,9).Fits(CourseType.Oni,12)&&F(Easy,1,5).Fits(CourseType.Easy,0)&&!F(Easy,2,5).Fits(CourseType.Easy,0)&&!RandomFilter.All.Fits(CourseType.Tower,5),"ランダム：★11以上・★0・タワー");
Check(F(99,-5,99)==RandomFilter.All&&F(-1,8,3)==new RandomFilter(null,8,8),"ランダム：おかしな設定を直す");
Check(F(-1,2,5).WithLow(7)==F(-1,7,7)&&F(-1,6,9).WithHigh(4)==F(-1,4,4),"ランダム：下と上が逆にならない");
{var both=F(5,8,10);Check(both.Code==5&&both.Fits(CourseType.Oni,8)&&both.Fits(CourseType.Edit,9)&&!both.Fits(CourseType.Hard,8)&&!both.Fits(CourseType.Oni,7)&&both!=F(Oni,8,10)&&both.WithLow(9).Code==5&&F(Oni,1,10).Code==Oni&&!F(Oni,1,10).Fits(CourseType.Edit,10),"ランダム：おにの表だけ・裏だけ・両方");
var two=new[]{(CourseType.Hard,8),(CourseType.Oni,9),(CourseType.Edit,10)};var r=new Random(1);int ura=0;for(int i=0;i<1000;i++)if(both.Pick(two,CourseType.Oni,r)==CourseType.Edit)ura++;Check(ura is >430 and <570&&F(5,10,10).Pick(two,CourseType.Oni,r)==CourseType.Edit,$"ランダム：両方のときは、表と裏が半分ずつ（裏 {ura}/1000）・★に合う方だけ");}
// 「おすすめ曲」（1/2）
Course Line(double gap,int count){var c=new Course{Type=CourseType.Oni};for(int i=0;i<count;i++)c.Notes.Add(new Note{Type=i%3==0?NoteType.Ka:NoteType.Don,TimeMs=i*gap,EndTimeMs=i*gap});return c;}
Check(ChartPower.Of(Line(100,600)) is >9.5f and <10.1f&&ChartPower.Of(Line(200,600)) is >4.7f and <5.1f,"難しさ：1秒に10個なら約10・5個なら約5");
Check(ChartPower.Of(Line(150,900))>ChartPower.Of(Line(150,300))&&ChartPower.Of(Line(150,10))==0,"難しさ：音符が多いほど上・少なすぎたら 0");
{var c=Line(200,600);float before=ChartPower.Of(c);c.Notes.Add(new Note{Type=NoteType.Roll,TimeMs=50,EndTimeMs=900});c.Notes.Add(new Note{Type=NoteType.Don,TimeMs=55,Branch=BranchType.Normal});Check(ChartPower.Of(c)==before,"難しさ：連打と、達人でない分岐は数えない");}
ChallengeList.Record Rec(float power,SongClearType clear=SongClearType.FullCombo,CourseType course=CourseType.Oni)=>new(course,clear,power);
Check(ChallengeList.Measure([Rec(5),Rec(6)])==null&&ChallengeList.Measure([])==null,"実力：記録が2つまでなら分からない");
Check(ChallengeList.Measure([Rec(4),Rec(6),Rec(7),Rec(8),Rec(12,SongClearType.Cleared)])!.Value.Power==7f,"実力：フルコンの上から3つの平均");
Check(Math.Abs(ChallengeList.Measure([Rec(6,SongClearType.Cleared),Rec(8,SongClearType.Cleared),Rec(10,SongClearType.Cleared)])!.Value.Power-7.6f)<.01f,"実力：フルコンが無ければ、クリアのまん中から");
Check(ChallengeList.Measure([Rec(5,course:CourseType.Hard),Rec(5,course:CourseType.Hard),Rec(4,course:CourseType.Normal)])!.Value is var hard&&hard.Plays(CourseType.Hard)&&!hard.Plays(CourseType.Oni),"実力：むずかしいで遊ぶ人には、むずかしいを出す");
var skill=new ChallengeList.Skill(8f,CourseType.Oni);
var pool=Enumerable.Range(0,600).Select(i=>new ChallengeList.Song($"{i}.tja",$"曲{i}",i%2==0?"アニメ":"クラシック",[(CourseType.Oni,4f+i%120*.07f),(CourseType.Hard,8.2f)])).ToList();
var today=ChallengeList.Build(skill,pool,g=>g=="アニメ"?1:0,1);
Check(today.Count==10&&today.All(p=>p.Above is >=0 and <=15&&p.Course==CourseType.Oni)&&today.Select(p=>p.Key).Distinct().Count()==10,"挑戦：10曲とも、実力の 0〜15% 上のおに");
Check(today.SequenceEqual(today.OrderBy(p=>p.Above))&&today.SequenceEqual(ChallengeList.Build(skill,pool.AsEnumerable().Reverse(),g=>g=="アニメ"?1:0,1)),"挑戦：やさしい順・同じ日は同じ曲");
Check(ChallengeList.Build(skill,pool,g=>0,2).Count(p=>today.Any(t=>t.Key==p.Key))<8,"挑戦：日が変わると入れ替わる");
int anime=0;for(int d=0;d<200;d++)anime+=ChallengeList.Build(skill,pool,g=>g=="アニメ"?1:0,d).Count(p=>int.Parse(p.Key[..^4])%2==0);Check(anime is >1200 and <1800,$"挑戦：好きなジャンルが多め（{anime/20.0:0}%）");
Check(ChallengeList.Build(skill,pool.Take(3).Select(s=>s with{Courses=[(CourseType.Oni,7.8f)]}),g=>0,1).Count==3,"挑戦：ちょうどいい曲が無ければ、近い曲");
Check(ChallengeList.Build(skill,Enumerable.Range(0,5).Select(i=>new ChallengeList.Song($"{i}",$"同じ曲","",[(CourseType.Oni,8.3f)])),g=>0,1).Count==1,"挑戦：同じ曲は1回だけ");
{var some=Enumerable.Range(0,30).Select(i=>Rec(5f+i*.2f,i<15?SongClearType.FullCombo:SongClearType.Cleared)).ToList();var know=ChallengeList.Measure(some)!.Value;var odds=ChallengeList.Odds(know,some);
Check(odds(5f)>.9&&odds(11f)<.1&&odds(7.8f) is >.3 and <.7&&odds(7f)>odds(8f)&&odds(8f)>odds(9f),"確率：やさしいほど高く、境目で半分くらい");
var few=ChallengeList.Odds(new(8f,CourseType.Oni),[Rec(8),Rec(8),Rec(8)]);Check(few(8f*1.15f) is >.1 and <.45&&few(8f*1.04f) is >.3 and <.75&&few(16f)<.1,"確率：記録が少なくても、0% や 100% に寄りすぎない");}
Console.WriteLine($"PASS: {passed} search filter checks");
