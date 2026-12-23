using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Alexish.Archive;

// Cheap, content-based prefilter used by folder discovery. JSON is scanned as
// a stream: only a fixed read buffer and a small token capture are kept, so a
// huge string or a valid chat far beyond the first 65536 bytes is not a limit.
// Only the root-level JSON arrays accepted by ExportPackage.ReadChats are
// considered. Marker words inside a string or under a foreign property do not
// make a file an export; Inspect still performs the complete validation.
internal static class ExportDetection
{
    private const int ReadBufferSize=64*1024;
    private const int MaxCapture=160;
    private const int MaxDepth=64;

    internal static bool Potential(Stream stream)
    {
        try
        {
            if(!stream.CanSeek)return false;
            stream.Position=0;
            var buffer=new byte[4096];
            int length=0;
            while(length<4)
            {
                int n=stream.Read(buffer,length,buffer.Length-length);
                if(n<=0)break;
                length+=n;
            }
            if(length>=4&&buffer[0]==0x50&&buffer[1]==0x4B&&buffer[2]==0x03&&buffer[3]==0x04)return true;
            int at=0;
            if(length>=3&&buffer[0]==0xEF&&buffer[1]==0xBB&&buffer[2]==0xBF)at=3;
            while(true)
            {
                for(;at<length;at++)
                {
                    byte b=buffer[at];
                    if(b is 32 or 9 or 10 or 13)continue;
                    return b==(byte)'[';
                }
                int n=stream.Read(buffer,0,buffer.Length);
                if(n<=0)return false;
                length=n;at=0;
            }
        }
        catch(Exception){return false;}
        finally{try{stream.Position=0;}catch(Exception){}}
    }

    internal static bool JsonHasImportData(Stream input)
    {
        try
        {
            if(!input.CanSeek)return false;
            input.Position=0;
            int head=input.ReadByte();
            if(head<0)return false;
            if(head==0xEF)
            {
                if(input.ReadByte()!=0xBB||input.ReadByte()!=0xBF)return false;
            }
            else input.Position=input.Position-1;
            return new JsonExportScanner(input).Detect();
        }
        catch(Exception){return false;}
        finally{try{input.Position=0;}catch(Exception){}}
    }

    private enum Role : byte { Root,Chat,Mapping,Node,Message,Author,ClaudeMessages,ClaudeMessage,Other }
    private enum Key : byte { None,Mapping,ChatMessages,Uuid,Name,CreatedAt,Content,Author,Message,Role,Text,Sender }

    private sealed class JsonExportScanner
    {
        private readonly Stream input;
        private readonly byte[] buffer=new byte[ReadBufferSize];
        private int position,length;
        private bool ended;
        private readonly byte[] capture=new byte[MaxCapture];
        private int captured;
        private bool captureOverflow,captureEscaped,stringNonWhitespace;
        private readonly byte[] numberText=new byte[64];
        private int numberLength;
        private bool numberOverflow;
        private readonly Role[] roles=new Role[MaxDepth+1];
        private readonly Key[] keys=new Key[MaxDepth+1];
        private readonly bool[] objects=new bool[MaxDepth+1];
        private readonly byte[] states=new byte[MaxDepth+1];
        private readonly bool[] comma=new bool[MaxDepth+1];
        private int depth;
        private bool found;
        private bool messageRole,messageContent,claudeSender,claudeContent,claudeUuid,claudeName,claudeCreated;
        private bool claudeMessagesArray,claudeEmptyArray;

        internal JsonExportScanner(Stream input)=>this.input=input;

        internal bool Detect()
        {
            int b=NextNonWhitespace();
            if(b!='[')return false;
            depth=0;roles[0]=Role.Root;objects[0]=false;keys[0]=Key.None;states[0]=0;comma[0]=false;
            while(true)
            {
                b=NextNonWhitespace();
                if(b<0)return false;
                int d=depth;
                if(objects[d])
                {
                    switch(states[d])
                    {
                        case 0:
                            if(b=='}')
                            {
                                if(comma[d])return false;
                                CloseCurrent();
                                if(found)return true;
                                continue;
                            }
                            if(b!='"')return false;
                            if(!ReadString())return false;
                            keys[d]=ClassifyKey();
                            comma[d]=false;
                            OnProperty(roles[d],keys[d]);
                            if(found)return true;
                            states[d]=1;
                            continue;
                        case 1:
                            if(b!=':')return false;
                            states[d]=2;
                            continue;
                        case 2:
                            states[d]=3;
                            if(!StartValue(b))return false;
                            if(found)return true;
                            continue;
                        default:
                            if(b==','){states[d]=0;comma[d]=true;continue;}
                            if(b=='}')
                            {
                                if(comma[d])return false;
                                CloseCurrent();
                                if(found)return true;
                                continue;
                            }
                            return false;
                    }
                }
                if(states[d]==0)
                {
                    if(b==']')
                    {
                        if(comma[d])return false;
                        if(d==0)return false;
                        CloseCurrent();
                        if(found)return true;
                        continue;
                    }
                    states[d]=3;comma[d]=false;
                    if(!StartValue(b))return false;
                    if(found)return true;
                    continue;
                }
                if(b==','){states[d]=0;comma[d]=true;continue;}
                if(b==']')
                {
                    if(comma[d])return false;
                    if(d==0)return false;
                    CloseCurrent();
                    if(found)return true;
                    continue;
                }
                return false;
            }
        }

        private bool StartValue(int b)
        {
            int d=depth;
            Role parent=roles[d];
            Key key=keys[d];
            if(parent==Role.ClaudeMessages)claudeEmptyArray=false;
            if(b=='{')
            {
                Role role=ObjectRole(parent,key);
                if(!Push(role,true))return false;
                OnContainerOpen(role);
                return true;
            }
            if(b=='[')
            {
                Role role=ArrayRole(parent,key);
                if(!Push(role,false))return false;
                OnContainerOpen(role);
                return true;
            }
            if(b=='"')
            {
                if(!ReadString())return false;
                OnStringValue(parent,key);
                return true;
            }
            if(b=='-'||(b>='0'&&b<='9'))
            {
                if(!ReadNumber(b))return false;
                OnNumberValue(parent,key);
                return true;
            }
            if(b=='t')return Expect("rue"u8);
            if(b=='f')return Expect("alse"u8);
            if(b=='n')return Expect("ull"u8);
            return false;
        }

        private static Role ObjectRole(Role parent,Key key)
        {
            if(parent==Role.Root)return Role.Chat;
            if(parent==Role.Mapping)return Role.Node;
            if(parent==Role.Node&&key==Key.Message)return Role.Message;
            if(parent==Role.Message&&key==Key.Author)return Role.Author;
            if(parent==Role.Chat&&key==Key.Mapping)return Role.Mapping;
            if(parent==Role.ClaudeMessages)return Role.ClaudeMessage;
            return Role.Other;
        }

        private static Role ArrayRole(Role parent,Key key)=>
            parent==Role.Chat&&key==Key.ChatMessages?Role.ClaudeMessages:Role.Other;

        private bool Push(Role role,bool isObject)
        {
            if(depth>=MaxDepth)return false;
            depth++;
            roles[depth]=role;objects[depth]=isObject;keys[depth]=Key.None;states[depth]=0;comma[depth]=false;
            return true;
        }

        private void OnContainerOpen(Role role)
        {
            if(role==Role.Chat)
            {
                claudeMessagesArray=false;claudeEmptyArray=false;claudeUuid=false;claudeName=false;claudeCreated=false;
                messageRole=false;messageContent=false;claudeSender=false;claudeContent=false;
            }
            else if(role==Role.Message)
            {
                messageRole=false;messageContent=false;
            }
            else if(role==Role.ClaudeMessages)
            {
                claudeMessagesArray=true;claudeEmptyArray=true;
            }
            else if(role==Role.ClaudeMessage)
            {
                claudeSender=false;claudeContent=false;
            }
        }

        private void OnProperty(Role role,Key key)
        {
            if(role==Role.Message&&key==Key.Content)
            {
                messageContent=true;
            }
            else if(role==Role.ClaudeMessage&&(key==Key.Text||key==Key.Content))
            {
                claudeContent=true;
            }
        }

        private void CloseCurrent()
        {
            Role role=roles[depth];
            if(role==Role.Message&&messageRole&&messageContent)found=true;
            else if(role==Role.ClaudeMessage&&claudeSender&&claudeContent)found=true;
            else if(role==Role.Chat&&claudeMessagesArray&&claudeEmptyArray&&claudeUuid&&claudeName&&claudeCreated)found=true;
            depth--;
        }

        private void OnStringValue(Role parent,Key key)
        {
            if(parent==Role.Author&&key==Key.Role)
            {
                messageRole=true;
                return;
            }
            if(parent==Role.ClaudeMessage&&key==Key.Sender)
            {
                claudeSender=true;
                return;
            }
            if(parent!=Role.Chat)return;
            if(key==Key.Uuid)
            {
                if(!captureOverflow)
                {
                    var value=DecodeCaptured();
                    if(value!=null&&!string.IsNullOrWhiteSpace(value))claudeUuid=true;
                }
                else if(stringNonWhitespace)claudeUuid=true;
            }
            else if(key==Key.Name)claudeName=true;
            else if(key==Key.CreatedAt&&!captureOverflow)
            {
                var value=DecodeCaptured();
                if(value!=null&&DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out _))claudeCreated=true;
            }
        }

        private void OnNumberValue(Role parent,Key key)
        {
            if(parent==Role.Chat&&key==Key.CreatedAt&&!numberOverflow&&
                double.TryParse(Encoding.ASCII.GetString(numberText,0,numberLength),
                    NumberStyles.Float,CultureInfo.InvariantCulture,out _))
                claudeCreated=true;
        }

        private bool ReadString()
        {
            captured=0;captureOverflow=false;captureEscaped=false;stringNonWhitespace=false;
            while(true)
            {
                int b=Next();
                if(b<0)return false;
                if(b=='"')return true;
                if(b=='\\')
                {
                    captureEscaped=true;
                    int e=Next();
                    if(e<0)return false;
                    if(e=='"'||e=='\\'||e=='/'||e=='b'||e=='f'||e=='n'||e=='r'||e=='t')
                    {
                        if(e=='"'||e=='\\'||e=='/'||e=='b')stringNonWhitespace=true;
                        Append((byte)'\\');Append((byte)e);
                        continue;
                    }
                    if(e=='u')
                    {
                        Append((byte)'\\');Append((byte)'u');
                        int value=0;
                        for(int i=0;i<4;i++)
                        {
                            int x=Next();
                            int h=HexValue(x);
                            if(h<0)return false;
                            value=(value<<4)|h;
                            Append((byte)x);
                        }
                        if(!char.IsWhiteSpace((char)value))stringNonWhitespace=true;
                        continue;
                    }
                    return false;
                }
                if(b<0x20)return false;
                if(b!=0x20)stringNonWhitespace=true;
                Append((byte)b);
            }
        }

        private void Append(byte b)
        {
            if(captured<MaxCapture)capture[captured++]=b;
            else captureOverflow=true;
        }

        private static int HexValue(int c)=>c switch
        {
            >= '0' and <= '9'=>c-'0',
            >= 'a' and <= 'f'=>c-'a'+10,
            >= 'A' and <= 'F'=>c-'A'+10,
            _=>-1
        };

        private string? DecodeCaptured()
        {
            if(captureOverflow)return null;
            if(!captureEscaped)return Encoding.UTF8.GetString(capture,0,captured);
            var quoted=new byte[captured+2];
            quoted[0]=(byte)'"';
            Buffer.BlockCopy(capture,0,quoted,1,captured);
            quoted[captured+1]=(byte)'"';
            try{return JsonSerializer.Deserialize<string>(quoted.AsSpan());}
            catch(JsonException){return null;}
        }

        private Key ClassifyKey()
        {
            if(captureOverflow)return Key.None;
            if(captureEscaped)
            {
                var name=DecodeCaptured();
                return name switch
                {
                    "mapping"=>Key.Mapping,
                    "chat_messages"=>Key.ChatMessages,
                    "uuid"=>Key.Uuid,
                    "name"=>Key.Name,
                    "created_at"=>Key.CreatedAt,
                    "content"=>Key.Content,
                    "author"=>Key.Author,
                    "message"=>Key.Message,
                    "role"=>Key.Role,
                    "text"=>Key.Text,
                    "sender"=>Key.Sender,
                    _=>Key.None
                };
            }
            var raw=capture.AsSpan(0,captured);
            if(raw.SequenceEqual("mapping"u8))return Key.Mapping;
            if(raw.SequenceEqual("chat_messages"u8))return Key.ChatMessages;
            if(raw.SequenceEqual("uuid"u8))return Key.Uuid;
            if(raw.SequenceEqual("name"u8))return Key.Name;
            if(raw.SequenceEqual("created_at"u8))return Key.CreatedAt;
            if(raw.SequenceEqual("content"u8))return Key.Content;
            if(raw.SequenceEqual("author"u8))return Key.Author;
            if(raw.SequenceEqual("message"u8))return Key.Message;
            if(raw.SequenceEqual("role"u8))return Key.Role;
            if(raw.SequenceEqual("text"u8))return Key.Text;
            if(raw.SequenceEqual("sender"u8))return Key.Sender;
            return Key.None;
        }

        private bool ReadNumber(int first)
        {
            numberLength=0;numberOverflow=false;
            int b=first;
            while(true)
            {
                if(!(b>='0'&&b<='9')&&b!='-'&&b!='+'&&b!='.'&&b!='e'&&b!='E')return false;
                if(numberLength<numberText.Length)numberText[numberLength++]=(byte)b;
                else numberOverflow=true;
                int p=Peek();
                if(p<0)return true;
                if(IsWhitespace(p)||p==','||p==']'||p=='}')return true;
                b=Next();
            }
        }

        private bool Expect(ReadOnlySpan<byte> rest)
        {
            foreach(var expected in rest)
                if(Next()!=expected)return false;
            return true;
        }

        private int NextNonWhitespace()
        {
            while(true)
            {
                int b=Next();
                if(b<0)return -1;
                if(IsWhitespace(b))continue;
                return b;
            }
        }

        private static bool IsWhitespace(int b)=>b==0x20||b==0x09||b==0x0A||b==0x0D;

        private int Peek()
        {
            if(position>=length)
            {
                if(ended)return -1;
                length=input.Read(buffer,0,buffer.Length);
                position=0;
                if(length<=0){ended=true;length=0;return -1;}
            }
            return buffer[position];
        }

        private int Next()
        {
            int b=Peek();
            if(b>=0)position++;
            return b;
        }
    }
}
