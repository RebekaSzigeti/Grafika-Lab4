using Silk.NET.Maths;
using Silk.NET.OpenGL;
using System.Globalization;

namespace Szeminarium1_24_02_17_2
{
    internal class ObjResourceReader
    {
        public static unsafe GlObject CreateTeapotWithColor(GL Gl, float[] faceColor)
        {
            uint vao = Gl.GenVertexArray();
            Gl.BindVertexArray(vao);

            List<float[]> objVertices; //az obj file v sorainak koordinatai, a csucsok tenyleges koordinatai
            List<float[]> objNormals; //az obj file vn sorainak normalvektorai, a normalvektorok tenyleges ertekei
            List<int[]> objFaces; // a face ek csucsindexei, melyik csucsok alkotnak egy face t?, indexeket tarol
            List<int[]> objFaceNormals; // a facekhez tartozo normalvektor indexeket, melyik normalvektor tartozik az adott face csucsaihoz?

            ReadObjDataForTeapot( out objVertices, out objNormals, out objFaces, out objFaceNormals);

            List<float> glVertices = new List<float>();
            List<float> glColors = new List<float>();
            List<uint> glIndices = new List<uint>();

            CreateGlArraysFromObjArrays( faceColor, objVertices, objNormals, objFaces, objFaceNormals, glVertices, glColors, glIndices );

            return CreateOpenGlObject(Gl, vao, glVertices, glColors, glIndices);
        }

        private static unsafe GlObject CreateOpenGlObject(GL Gl, uint vao, List<float> glVertices, List<float> glColors, List<uint> glIndices)
        {
            uint offsetPos = 0;
            uint offsetNormal = offsetPos + (3 * sizeof(float));
            uint vertexSize = offsetNormal + (3 * sizeof(float));

            uint vertices = Gl.GenBuffer();
            Gl.BindBuffer(GLEnum.ArrayBuffer, vertices);
            Gl.BufferData(GLEnum.ArrayBuffer, (ReadOnlySpan<float>)glVertices.ToArray().AsSpan(), GLEnum.StaticDraw);
            Gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, vertexSize, (void*)offsetPos);
            Gl.EnableVertexAttribArray(0);

            Gl.EnableVertexAttribArray(2);
            Gl.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, vertexSize, (void*)offsetNormal);

            uint colors = Gl.GenBuffer();
            Gl.BindBuffer(GLEnum.ArrayBuffer, colors);
            Gl.BufferData(GLEnum.ArrayBuffer, (ReadOnlySpan<float>)glColors.ToArray().AsSpan(), GLEnum.StaticDraw);
            Gl.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, 0, null);
            Gl.EnableVertexAttribArray(1);

            uint indices = Gl.GenBuffer();
            Gl.BindBuffer(GLEnum.ElementArrayBuffer, indices);
            Gl.BufferData(GLEnum.ElementArrayBuffer, (ReadOnlySpan<uint>)glIndices.ToArray().AsSpan(), GLEnum.StaticDraw);

            // release array buffer
            Gl.BindBuffer(GLEnum.ArrayBuffer, 0);
            uint indexArrayLength = (uint)glIndices.Count;

            return new GlObject(vao, vertices, colors, indices, indexArrayLength, Gl);
        }


        private static unsafe void CreateGlArraysFromObjArrays( float[] faceColor, List<float[]> objVertices, List<float[]> objNormals,
            List<int[]> objFaces, List<int[]> objFaceNormals, List<float> glVertices, List<float> glColors, List<uint> glIndices)
        {
            Dictionary<string, int> glVertexIndices = new Dictionary<string, int>();

            //vegigmegyunk az osszes face en
            for (int faceIndex = 0; faceIndex < objFaces.Count; ++faceIndex)
            {

                //az objFace az aktualis face csucsindexeit tartalmazza
                var objFace = objFaces[faceIndex];

                // csucsok poziciojainak lekerese
                //az aktualis haromszog harom csucsanak harom koordinatajat kerem le
                var aObjVertex = objVertices[objFace[0] - 1];
                var a = new Vector3D<float>( aObjVertex[0], aObjVertex[1], aObjVertex[2]
                );

                var bObjVertex = objVertices[objFace[1] - 1];
                var b = new Vector3D<float>( bObjVertex[0], bObjVertex[1], bObjVertex[2]);

                var cObjVertex = objVertices[objFace[2] - 1];
                var c = new Vector3D<float>(cObjVertex[0], cObjVertex[1], cObjVertex[2]);

                // normalvektor kiszamitasa - fallback
                var calculatedNormal = Vector3D.Normalize( Vector3D.Cross(b - a, c - a));

                //vegigmegyunk a face csucsain
                for (int i = 0; i < objFace.Length; ++i)
                {
                    //lekerjuk az aktualis csucs poziciojat
                    var objVertex = objVertices[objFace[i] - 1];

                    Vector3D<float> normal;

                    //lekerjuk az aktualis csucshoz tartozo normalvektor indexet
                    int normalIndex = objFaceNormals[faceIndex][i];

                    // elso eset: van normalvektor
                    if (normalIndex != -1)
                    {
                        // lekerjuk az objnormals listabol
                        var objNormal = objNormals[normalIndex - 1];

                        normal = Vector3D.Normalize( new Vector3D<float>(objNormal[0], objNormal[1], objNormal[2]));
                    }
                    // masodik eset: nincs normalvektor
                    else
                    {
                     
                        normal = calculatedNormal;
                    }


                    //opengl vertex osszeeallitasa
                    List<float> glVertex = new List<float>();

                    glVertex.AddRange(objVertex);

                    glVertex.Add(normal.X);
                    glVertex.Add(normal.Y);
                    glVertex.Add(normal.Z);

                    //ebbol keszitunk egy kulcsot ami a poziciot es a normalvektort egyutt azonositja

                    var glVertexStringKey = string.Join(" ", glVertex);
                   

                    //ha ez a pozicio- normalvektor kombinacio meg nincs a dictionaryben, hozzaadjuk a vertexlistahoz es a szinlistahoz
                    if (!glVertexIndices.ContainsKey(glVertexStringKey))
                    {
                        glVertices.AddRange(glVertex);
                        glColors.AddRange(faceColor);

                        //az indexlistaba is bekerul az adott vertex indexe
                        glVertexIndices.Add(glVertexStringKey, glVertexIndices.Count);
                    }

                    glIndices.Add((uint)glVertexIndices[glVertexStringKey]);
                }
            }
        }



        private static unsafe void ReadObjDataForTeapot( out List<float[]> objVertices, out List<float[]> objNormals,
            out List<int[]> objFaces, out List<int[]> objFaceNormals)
        {
            objVertices = new List<float[]>();
            objNormals = new List<float[]>();
            objFaces = new List<int[]>();
            objFaceNormals = new List<int[]>();

            using (Stream objStream = typeof(ObjResourceReader).Assembly.GetManifestResourceStream("Szeminarium1_24_02_17_2.Resources.bunny.obj"))
            using (StreamReader objReader = new StreamReader(objStream))
            {
                //a file sorainak feldolgozasa
                while (!objReader.EndOfStream)
                {
                    var line = objReader.ReadLine();

                    //ures sorokat es a kommenteket kihagyjuk
                    if (String.IsNullOrWhiteSpace(line) || line.Trim().StartsWith("#"))
                        continue;

                    //sort szokozok menten feldaraboljuk
                    var lineData = line.Trim().Split( new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries );

                    switch (lineData[0])
                    {
                        //csucsok beolvasasa, ha a sor v  vel kezdodik akkor csucskoordinatakat olvasunk be
                        case "v":
                            {
                                float[] vertex = new float[3];

                                for (int i = 0; i < 3; ++i)
                                    vertex[i] = float.Parse( lineData[i + 1], CultureInfo.InvariantCulture);

                                objVertices.Add(vertex);
                                break;
                            }

                        //normalvektorok beolvasasa
                        case "vn":
                            {
                                float[] normal = new float[3];

                                for (int i = 0; i < 3; ++i)
                                    normal[i] = float.Parse(lineData[i + 1], CultureInfo.InvariantCulture);

                                objNormals.Add(normal);
                                break;
                            }

                        // face ek beolvasasa
                        case "f":
                            {
                                //meghatarozzuk hany csucsa van a face nek
                                // -1 -> az elso elem maga az f, a tobbi pedig a csucsokhoz tatozo indexadat
                                int vertexCount = lineData.Length - 1;

                                //a csucsok indexei
                                int[] face = new int[vertexCount];

                                //a normalvektorok indexei
                                int[] faceNormals = new int[vertexCount];

                                for (int i = 0; i < vertexCount; ++i)
                                {
                                    //split -> feldarabolja az egyes csucsokhoz tartozo indexeket
                                    var indices = lineData[i + 1].Split('/');

                                    // eltaroljuk a csucs indexet
                                    face[i] = int.Parse(indices[0]);

                                    // alapertelmezetten azt feltetelezzuk hogy nincs megadva normalvektor
                                    faceNormals[i] = -1;

                                    //ha a harmadik index letezik es nem ures akkor beolvassuk a normalvektor indexet is
                                    if (indices.Length == 3 && indices[2] != "")
                                    {
                                        faceNormals[i] = int.Parse(indices[2]);
                                    }
                                }

                                // a ket tombot eltaroljuk a megfelelo listakban
                                objFaces.Add(face);
                                objFaceNormals.Add(faceNormals);
                                break;
                            }
                    }
                }
            }
        }

    }
}
