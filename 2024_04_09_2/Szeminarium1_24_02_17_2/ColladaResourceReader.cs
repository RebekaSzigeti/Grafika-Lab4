
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Silk.NET.Vulkan;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace Szeminarium1_24_02_17_2
{
    internal class ColladaResourceReader
    {
        //a collada xml fileoknak van egy xml namespace uk
        private const string NamespaceUri = "http://www.collada.org/2005/11/COLLADASchema";

        //a collada fileokban a lebegopontos szamok altalaban ponttal vannak elvalasztva, ha a szamaokat a szamitogep aktualis beallitasai
        //szerint olvasnank be, ugy hogy pl a vesszo az elvalaszto, problemak adodhatnak
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        //a collada mesh bol kiolvasott adatokat tarolja
        private class GeometryData
        {
            //ebben taroljuk a geometriai adatforrasokat. a source id ja a dictionary kulcsa, az ertek pedig a hozza tartozo poziciovektorok listaja
            public Dictionary<string, List<float[]>> Sources { get; } = new();

            //a vertices elemek azonositojat kapcsolja ossze a poziciokat tartalmazo source azonositojaval
            public Dictionary<string, string> VertexPositions { get; } = new();

            //ugyanez az elv csak normalvektorokra
            public Dictionary<string, string> VertexNormals { get; } = new();
        }

        //egy feluleti csusponthoz ket indexet tarolunk
        private struct Corner
        {
            //melyik poziciovektort kell hasznalni?
            public int PositionIndex;

            //melyik normalvektort kell hasznalni?
            public int NormalIndex;

            public Corner(int positionIndex, int normalIndex)
            {
                PositionIndex = positionIndex;
                NormalIndex = normalIndex;
            }
        }

        //faceColor -> a modell szine, RGBA formatumban
        public static unsafe GlObject CreateColladaWithColor( GL Gl, float[] faceColor, string fileName = "cube.dae")
        {

            //xml file betoltese
            XmlDocument document = new XmlDocument();

            using Stream stream = typeof(ColladaResourceReader).Assembly.GetManifestResourceStream(
                        $"Szeminarium1_24_02_17_2.Resources.{fileName}") ?? throw new Exception($"Nem található a {fileName} resource.");

            document.Load(stream);


            //xml namespace kezelese
            //xmlnamespacemanager segitsegevel hozzarendelunk egy rovid nevet a namespace hez
            //ez azert kell mert a collada xml ben a geometry, mesh, source, node elemenk mind ebbe a namespace be tartoznak
            XmlNamespaceManager ns = new XmlNamespaceManager(document.NameTable);

            ns.AddNamespace("c", NamespaceUri);

            //adatok tarolasara szolgalo listak
            List<float> glVertices = new(); //poziciok es normalvektorok
            List<float> glColors = new(); //vertex szinei
            List<uint> glIndices = new(); // a kirajzolando vertexek indexei

            //a megfelelo visual scene megkeresese
            XmlNode visualSceneInstance = document.SelectSingleNode( "//c:scene/c:instance_visual_scene", ns);

            XmlNode visualScene = null;

            //a scene azonositojanak kiolvasasa
            if (visualSceneInstance != null)
            {
                string sceneId = RemoveHash(visualSceneInstance.Attributes["url"].Value);

                visualScene = document.SelectSingleNode( $"//c:library_visual_scenes/c:visual_scene[@id='{sceneId}']", ns);
            }

            //ha az xml ben nincs instance_visual_scene vagy nem sikerult megtalalni a hozza tartozo scenet ,akkor
            //megprobaljuk megkeresni az elso visual_scene elemet
            if (visualScene == null)
            {
                visualScene = document.SelectSingleNode( "//c:library_visual_scenes/c:visual_scene", ns);
            }

            //ha talalunk visual scenet,akkor annak kozvetlen gyermek node elemein vegigmegyunk
            //minden node ot atadunk a processnode fuggvenynek
            // node -> az eppen feldolgozando xml node, identity -> kezdeti transzformacio, document -> teljes xml doc, ns -> xml ns kezelo
            // glvertices -> ide gyujtjuk a poziciokat es normalokat, glcolors-> ide gyujtjuk a szineket, glindices -> ide gyujtjuk az indexeket
            //facecolor -> modellhez hasznalt szin
            //identity -> 4x4 es identitasmatreixot hoz letre, ez nem valtoztatja meg a koordinatakat
            if (visualScene != null)
            {
                foreach (XmlNode node in visualScene.SelectNodes("c:node", ns))
                {
                    ProcessNode( node, Identity(), document, ns, glVertices, glColors, glIndices, faceColor);
                }
            }
            else
            {
                // Ha nincs visual_scene, a geometriákat
                // identitás-transzformációval dolgozzuk fel.

                //ha nincs visual scene, akkor kozvetlenul a library geometries alatt talalhato geometriakat dolgozzuk fel
                //ebben az esetben minden geometria identitas transzformacioval kerul feldolgozasra
                // kulonbseg: ha van scene a node hierarchiat es a transzformaciokat is figyelembe vesszuk
                // ha nincs scene, kozvetlenul a geometriakat dolgozzuk fel
                XmlNodeList geometries = document.SelectNodes( "//c:library_geometries/c:geometry", ns);

                foreach (XmlNode geometry in geometries)
                {
                    ProcessGeometry( geometry, Identity(), ns, glVertices, glColors, glIndices, faceColor);
                }
            }

            //ha egyetlen indexet sem sikerult eloallitani akkkor kivetelt dobunk
            if (glIndices.Count == 0)
                throw new Exception("A COLLADA fájl nem tartalmaz feldolgozható felületeket");

           

            return CreateOpenGlObject(Gl, glVertices, glColors, glIndices);
        }

       

        //node -> az aktualisan feldolgozott xml node, parenttransform -> a szulo nodeoktol orokolt transzformacio, doc -> a teljes collada doc
        //ns -> xml ns kezelo, gelvertices -> a poziciok es normalok gyujtesere szolgalo lista , facecolor -> a modellhez hasznalt szin
        //glcolors -> szinek listaja, glindices -> a vertexindexek listaja
        private static void ProcessNode( XmlNode node, float[] parentTransform, XmlDocument document, XmlNamespaceManager ns,
            List<float> glVertices, List<float> glColors, List<uint> glIndices, float[] faceColor)
        {

            //lokalis transzformaciok inicializalasa identitasmatrixxal
            float[] localTransform = Identity();


            //transzformaciok kiolvasasa, vegigmegy az aktualis node kozvetlen gyermekein
            foreach (XmlNode child in node.ChildNodes)
            {
                //ellenorizzuk h az elem valamely altalunk kezelt transzformacio e
                //matrix -> kozvetlenul megadott 4x4 es matrix, translate -> eltolas, scale -> meretezes
                if (child.LocalName == "matrix" || child.LocalName == "translate" || child.LocalName == "rotate" || 
                    child.LocalName == "scale")
                {
                    // az xml elem tartalmat egy 4x4 es matrixxa alakitja
                    float[] transform = ReadTransform(child);

                    //ha egy node tobb transzformaciot tartalmaz, akkor azokbol egyetlen eredo matrixot kell keszitenunk
                    // a kod xml ben szereplo sorrendben dolgozza fel oket, es minden uj matrixot jobbrol szoroz hozza az eddigi eredmenyhez
                    localTransform = Multiply(localTransform, transform);
                }
            }

            //vilagtranszformacio kiszamitasa, az aktualis node teljes transzformaciojat tartalmazza
            float[] worldTransform = Multiply(parentTransform, localTransform);


            //node tartalmanak feldolgozasa
            foreach (XmlNode child in node.ChildNodes)
            {
                // instance geometry feldolgozasa
                if (child.LocalName == "instance_geometry")
                {
                    string geometryId = RemoveHash(child.Attributes["url"].Value);

                    //megkeressuk a hozza tartozo geometria definiciot
                    //geometry -> a geometria definicioja, vagyis maga a mesh es adatai
                    //instanse geometry -> egy hivatkozas erre a geometriara, azt mondja meg hogy ezt a geometriat az aktualis node hasznalja
                    XmlNode geometry = document.SelectSingleNode( $"//c:library_geometries/c:geometry[@id='{geometryId}']", ns);

                    if (geometry != null)
                    {
                        ProcessGeometry(geometry, worldTransform, ns, glVertices, glColors, glIndices, faceColor);
                    }
                }
                //gyermek node ok rekurziv feldolgozasa
                else if (child.LocalName == "node")
                {
                    ProcessNode( child, worldTransform, document, ns, glVertices, glColors, glIndices, faceColor);
                }
            }
        }

        //transzformaciok beolvasasa
        //a collada egy objektum helyzetet, meretet es elforgatasat tobbfelekeppenn is megadhatja: matrix, translate, scale, rotation
        //a metodus feladata hogy barmelyik elembol egy 16 elemu float matrixot keszitsen
        private static float[] ReadTransform(XmlNode node)
        {

            //az xml ek tartalma szovegkent erkezik, ezt egy float tombbe alakitja
            float[] values = ParseFloats(node.InnerText);

            switch (node.LocalName)
            {
                case "matrix":
                    if (values.Length != 16)
                        throw new Exception("Hibás COLLADA matrix.");

                    float[] matrix = new float[16];
                    for (int row = 0; row < 4; row++)
                    {
                        for (int column = 0; column < 4; column++)
                        {
                            matrix[column * 4 + row] = values[row * 4 + column];
                        }
                    }
                    return matrix;

                case "translate":
                    if (values.Length < 3)
                        throw new Exception("Hibás translate transzformáció.");

                    float[] translation = Identity();

                    translation[12] = values[0];
                    translation[13] = values[1];
                    translation[14] = values[2];

                    return translation;

                case "scale":
                    if (values.Length < 3)
                        throw new Exception("Hibás scale transzformáció.");

                    float[] scale = Identity();

                    scale[0] = values[0];
                    scale[5] = values[1];
                    scale[10] = values[2];

                    return scale;

                case "rotate":
                    if (values.Length < 4)
                        throw new Exception("Hibás rotate transzformáció.");

                    return CreateRotation( values[0],values[1],values[2], values[3]);

                default:
                    return Identity();
            }
        }


        //megkeresi a mesh-t, kiolvassa belőle a szükséges adatokat, majd feldolgozza a benne található felületeket
        //geometry -> az XML-ben található konkrét geometry elem, transform -> az objektumra érvényes transzformációs mátrix
        // glvertices -> a kirajzoláshoz szükséges pozíció- és normáladatok, facecolors -> az objektumhoz rendelt szín
        private static void ProcessGeometry(
            XmlNode geometry,
            float[] transform,
            XmlNamespaceManager ns,
            List<float> glVertices,
            List<float> glColors,
            List<uint> glIndices,
            float[] faceColor)
        {

            //megkeressuk a mesht
            //egy COLLADA geometry tartalmazhat egy mesh elemet, ebben találhatók a geometriai adatok

            XmlNode mesh = geometry.SelectSingleNode("c:mesh", ns);

            // ha nincs mesh, nincs mit feldolgozni, ezért visszatérünk
            if (mesh == null)
                return;

            //ez a metódus összegyűjti a mesh-ben található adatforrásokat:
            //-pozíciókat(POSITION)
            //-normálvektorokat(NORMAL)
            //-a vertices elemek és a hozzájuk tartozó források kapcsolatát.
            GeometryData data = ReadGeometryData(mesh, ns);

            //feldolgozzuk a mesh feluleteit
            foreach (XmlNode primitive in mesh.ChildNodes)
            {
                // a mesh tobbfele feluletleirast kezel, a jelenlegi kod harom tipust kezel
                /*
                 * triangles: eleve háromszögekre bontott felületek
                    polylist: olyan sokszögek, amelyek csúcsainak számát a vcount adja meg
                    polygons: különálló sokszögek
                 * 
                 */
                if (primitive.LocalName == "triangles" ||
                    primitive.LocalName == "polylist" ||
                    primitive.LocalName == "polygons")
                {
                    //a COLLADA-ban leírt geometriai adatokból OpenGL által használható vertex- és indexadatok lesznek
                    ProcessPrimitive(
                        primitive,
                        data,
                        transform,
                        ns,
                        glVertices,
                        glColors,
                        glIndices,
                        faceColor);
                }
            }
        }



        //kiolvassa a mesh-ből a geometriai adatokat, és összekapcsolja az XML-ben található hivatkozásokat
        private static GeometryData ReadGeometryData( XmlNode mesh, XmlNamespaceManager ns)
        {

            //létrehozunk egy GeometryData objektumot, amelyben tárolni fogjuk a beolvasott adatokat
            GeometryData data = new GeometryData();

            //megkeressük a mesh közvetlen gyerekeiként szereplő összes source elemet, majd egyenként feldolgozzuk őket
            //COLLADA-ban a source tartalmazza a tényleges numerikus adatokat
            XmlNodeList sources = mesh.SelectNodes("c:source", ns);

            foreach (XmlNode source in sources)
            {
                //a source azonosítójának kiolvasása
                string sourceId = source.Attributes["id"].Value;

                //a float_array megkeresése, a float_array tartalmazza a tényleges számokat
                XmlNode floatArray = source.SelectSingleNode("c:float_array", ns);

                //ha nincs ilyen elem, akkor ezt a source-ot kihagyjuk, és továbblépünk a következőre
                if (floatArray == null)
                    continue;

                //szamok beolvasasa
                float[] values = ParseFloats(floatArray.InnerText);

                //az accessor megmondja, hogyan kell értelmezni a float_array számait
                XmlNode accessor = source.SelectSingleNode("c:technique_common/c:accessor", ns);

                //a stride azt jelenti, hogy hány szám tartozik egy adategységhez
                //alapertelmezetten 3 at hasznalunk, ha az accessor vagy a stride hianyzik
                int stride = 3;

                if (accessor != null && accessor.Attributes["stride"] != null)
                {
                    stride = int.Parse(accessor.Attributes["stride"].Value, Culture);
                }

                // ketkomponensu adatok kihagyasa (a ketdimenzius texturakoordinatakra most nincs szuksegunk)
                if (stride < 3)
                    continue;

              
                List<float[]> vectors = new();

                //vektorok letrehozasa
                //ez a ciklus a hosszú számtömböt különálló háromdimenziós vektorokra bontja
                for (int i = 0; i + 2 < values.Length; i += stride)
                {
                    vectors.Add(new[]
                    {
                        values[i],
                        values[i + 1],
                        values[i + 2]
                    });
                }

                //a létrehozott vektorokat eltároljuk a Sources szótárban, a source azonosítójával
                data.Sources[sourceId] = vectors;
            }




            //vertices elemek feldolgozasa
            //a vertices elem összekapcsolja a geometriai csúcspontokat az adatforrásokkal

            XmlNodeList verticesNodes = mesh.SelectNodes("c:vertices", ns);

            foreach (XmlNode vertices in verticesNodes)
            {
                //a vertices azonosítójának kiolvasása
                string verticesId = vertices.Attributes["id"].Value;

                //a hozza tartozo input elemek bejarasas
                foreach (XmlNode input in vertices.SelectNodes("c:input", ns))
                {
                    //semantic: milyen típusú adatot jelöl
                    string semantic = input.Attributes["semantic"].Value;

                    //source: melyik adatforrásra hivatkozik
                    string sourceId =RemoveHash(input.Attributes["source"].Value);

                    //attól függően, hogy milyen típusú adatot jelöl az input, eltároljuk a megfelelő szótárban
                    if (semantic == "POSITION")
                        data.VertexPositions[verticesId] = sourceId;

                    if (semantic == "NORMAL")
                        data.VertexNormals[verticesId] = sourceId;
                }
            }

            return data;
        }

        
        //az xml ben leirt feluletekbol tenylegesen kirajzolhato haromszogek lesznek
        // primitive -> az aktualis felulet xml eleme ( triangles, polylist vagy polygons), data -> a readgeometrydata() altal osszegyujtott adatok
        // transform -> az objektumra ervenyes transzformacio, ns -> XML namespace, glvertices -> pozicio es normaladatok, glcolors -> a csucsok szinadatai
        //glindices -> a kirajzolashoz hasznalt indexek, facecolor -> az aktualis felulet szine 
        private static void ProcessPrimitive(
            XmlNode primitive,
            GeometryData data,
            float[] transform,
            XmlNamespaceManager ns,
            List<float> glVertices,
            List<float> glColors,
            List<uint> glIndices,
            float[] faceColor)
        {
            //eloszor megkeressuk az aktualis felulet osszes input elemet, ezek mondjak meg hogy a felulet milyen adatokat hasznal
            XmlNodeList inputs = primitive.SelectNodes("c:input", ns);

            //kezdoertekek
            // a pozicio indexenek helye az indexlistaban
            int positionOffset = -1;

            //a normal indexenek helye
            int normalOffset = -1;

            //hany index tartozik egy csucshoz
            int stride = 0;

            //melyik source tartalmazza a poziciokat
            string positionSource = null;

            //melyik source tartalmazza a normalokat  
            string normalSource = null;


            //az inputok bejarasa
            foreach (XmlNode input in inputs)
            {

                //Minden inputnál kiolvassuk a semantic és az offset értékét.
                //Az offset azt mondja meg, hogy az adott adat indexe hányadik helyen szerepel egy csúcshoz tartozó indexcsoportban
                string semantic = input.Attributes["semantic"].Value;

                int offset = 0;

                if (input.Attributes["offset"] != null)
                {
                    offset = int.Parse(input.Attributes["offset"].Value, Culture);
                }

                //Mindig eltárolja az eddig ismert legnagyobb offset + 1 értéket
                stride = Math.Max(stride, offset + 1);

                //Ezután kiolvassuk a hivatkozott source azonosítóját
                string sourceId = RemoveHash(input.Attributes["source"].Value);

                //A következő három ág dönti el, hogy melyik adatot találtuk meg
                if (semantic == "VERTEX")
                {

                    //A VERTEX általában egy vertices elemre hivatkozik, nem közvetlenül egy source-ra
                    positionOffset = offset;

                    //A data.VertexPositions szótárból megkeressük, hogy ehhez melyik pozícióforrás tartozik

                    if (!data.VertexPositions.TryGetValue( sourceId, out positionSource))
                    {
                        throw new Exception(
                            "A VERTEX nem tartalmaz POSITION forrást.");
                    }

                    //Ezután a kód ellenőrzi, hogy a vertices elem normálforrást is tartalmaz-e
                    if (normalOffset < 0 && data.VertexNormals.TryGetValue(sourceId, out string vertexNormalSource))
                    {
                        //Ha van ilyen, akkor a normálforrást is eltároljuk.

                        //Azért ugyanaz az offset, mert a VERTEX-en belüli pozíció és normál ugyanazzal az indexszel van azonosítva
                        normalSource = vertexNormalSource;
                        normalOffset = offset;
                    }
                }
                else if (semantic == "POSITION")
                {
                    //Előfordulhat, hogy a felület nem VERTEX-en keresztül, hanem közvetlenül egy POSITION source-ra hivatkozik
                    //Ilyenkor egyszerűen eltároljuk a forrás azonosítóját és offsetjét
                    positionOffset = offset;
                    positionSource = sourceId;
                }
                else if (semantic == "NORMAL")
                {
                    //Ha külön normál input található, akkor eltároljuk a normálforrást és annak offsetjét
                    //Ez a külön NORMAL input felülírhatja a VERTEX-en keresztül megadott normálforrást
                    normalOffset = offset;
                    normalSource = sourceId;
                }
            }

            //Először ellenőrizzük, hogy van-e pozícióforrás, Ha nincs, nem tudjuk kirajzolni a geometriát
            if (positionOffset < 0 || positionSource == null)
                throw new Exception("Nem található POSITION adat a felületben.");

            //Ezután megkeressük a pozíciókat a Sources szótárban
            if (!data.Sources.TryGetValue(positionSource, out List<float[]> positions))
            {
                throw new Exception("Nem található a POSITION source.");
            }

            List<float[]> normals = null;

            //A normálforrás megkeresése
            // Ha van külön normálforrás, megpróbáljuk kiolvasni.Ha nincs, a normals null marad.
            //a program képes normálvektorok nélkül is feldolgozni a geometriát: ilyenkor később maga számolja ki őket
            if (normalSource != null)
                data.Sources.TryGetValue(normalSource, out normals);

            //A felület háromszögekre bontása
            //Létrehozunk egy listát, amely a háromszögeket fogja tárolni
            //Egy háromszög három Corner objektumból áll
            //A Corner egy csúcspont adatait tárolja, például a pozíció indexét, a normál indexét
            //Tehát nem közvetlenül a koordinátákat tároljuk itt, hanem azt, hogy melyik pozíciót és normált kell majd felhasználni
            List<List<Corner>> triangles = new();

            //Háromféle felületet kezelünk
            if (primitive.LocalName == "triangles")
            {
                //A triangles esetében az XML már eleve háromszögekre bontva tárolja a felületet
                //a p elem tartalmazza az indexeket
                XmlNode p = primitive.SelectSingleNode("c:p", ns);

                if (p != null)
                {
                    int[] indices = ParseInts(p.InnerText);
                    //A cornerCount megmutatja, hány csúcshoz tartozó indexcsoportunk van
                    //Azért osztjuk el a tömb hosszát a stride-dal, mert egy csúcshoz több index is tartozhat
                    int cornerCount = indices.Length / stride;

                    //A ciklus hármasával halad, mert egy háromszög három csúcsból áll
                    for (int i = 0; i + 2 < cornerCount; i += 3)
                    {
                        triangles.Add(new List<Corner>
                        {
                            //A ReadCorner() az adott csúcshoz tartozó pozíció- és normálindexeket olvassa ki, és egy Corner objektumot ad vissza
                            ReadCorner(indices, i, stride,
                                positionOffset, normalOffset,
                                positions, normals),

                            ReadCorner(indices, i + 1, stride,
                                positionOffset, normalOffset,
                                positions, normals),

                            ReadCorner(indices, i + 2, stride,
                                positionOffset, normalOffset,
                                positions, normals)
                        });
                    }
                }
            }
            //A polylist már nem feltétlenül háromszögeket tartalmaz, hanem tetszőleges sokszögeket
            else if (primitive.LocalName == "polylist")
            {
                //Két fontos XML-eleme van
                //vcount: megmondja, hogy az egyes sokszögek hány csúcsból állnak
                //p: tartalmazza a csúcsok indexeit
                XmlNode vcountNode = primitive.SelectSingleNode("c:vcount", ns);

                XmlNode pNode = primitive.SelectSingleNode("c:p", ns);

                if (vcountNode != null && pNode != null)
                {
                    //Beolvassuk a csúcsok számát és az indexeket
                    int[] vertexCounts = ParseInts(vcountNode.InnerText);
                    int[] indices = ParseInts(pNode.InnerText);

                    //Az indexPosition azt mutatja, hogy éppen hol tartunk az indexlistában
                    int indexPosition = 0;

                    //Ezután minden sokszöget külön feldolgozunk
                    foreach (int vertexCount in vertexCounts)
                    {
                        //Létrehozunk egy polygon listát, amely az aktuális sokszög csúcsait tartalmazza
                        List<Corner> polygon = new();

                        for (int i = 0; i < vertexCount; i++)
                        {
                            //A cornerIndex az aktuális csúcs indexcsoportjának sorszáma. Azért osztjuk el a stride-dal,
                            //mert az indexPosition a teljes indextömbben elfoglalt pozíciót mutatja
                            int cornerIndex = indexPosition / stride;

                            polygon.Add(
                                ReadCorner(
                                    indices,
                                    cornerIndex,
                                    stride,
                                    positionOffset,
                                    normalOffset,
                                    positions,
                                    normals));

                            indexPosition += stride;
                        }

                        //A AddPolygonTriangles() háromszögekre bontja a sokszöget, és hozzáadja az eredményt a triangles listához
                        AddPolygonTriangles(polygon, triangles);
                    }
                }
            }
            //A polygons esetében minden sokszög külön <p> elemben szerepel
            else if (primitive.LocalName == "polygons")
            {
                XmlNodeList polygons = primitive.SelectNodes("c:p", ns);

                //Ezért itt az összes p elemen végigmegyünk
                foreach (XmlNode p in polygons)
                {

                    //Az aktuális sokszög indexeit beolvassuk, és kiszámítjuk a csúcsok számát
                    int[] indices = ParseInts(p.InnerText);

                    int cornerCount = indices.Length / stride;

                    List<Corner> polygon = new();

                    //Minden csúcshoz létrehozunk egy Corner objektumot, majd az egész sokszöget háromszögekre bontjuk
                    for (int i = 0; i < cornerCount; i++)
                    {
                        polygon.Add(
                            ReadCorner(
                                indices,
                                i,
                                stride,
                                positionOffset,
                                normalOffset,
                                positions,
                                normals));
                    }

                    AddPolygonTriangles(polygon, triangles);
                }
            }

            // A háromszögek OpenGL vertexadatokká alakítása

            //Végigmegyünk az összes létrehozott háromszögön
            foreach (List<Corner> triangle in triangles)
            {
                //Minden háromszögnek három csúcspontja van
                //Először létrehozunk egy háromelemű tömböt, amelyben a transzformált pozíciókat tároljuk
                float[][] transformedPositions = new float[3][];

                for (int i = 0; i < 3; i++)
                {
                    //megkeressük az aktuális csúcs pozícióját
                    float[] position = positions[triangle[i].PositionIndex];

                    //alkalmazza rá az objektum transzformációs mátrixát
                    //Az eredményt eltároljuk a transformedPositions tömbben
                    transformedPositions[i] = TransformPosition(transform, position);
                }

                //Ha nincs külön normálforrásunk, akkor a háromszög csúcspontjaiból kiszámítjuk a normálvektort
                float[] calculatedNormal = CalculateNormal( transformedPositions[0], transformedPositions[1], transformedPositions[2]);

                // Most egyesével feldolgozzuk a háromszög három csúcsát
                foreach (Corner corner in triangle)
                {
                    //Először megkeressük és transzformáljuk az aktuális pozíciót
                    float[] position = TransformPosition(transform, positions[corner.PositionIndex]);

                    float[] normal;

                    //Ezután eldöntjük, hogy van-e hozzá külön normálvektorunk
                    //Két lehetőség van
                    //Van normálvektor az XML-ben: kiolvassuk és a TransformNormal() segítségével transzformáljuk
                    //Nincs normálvektor: az előbb kiszámított háromszög-normálvektort használjuk
                    if (normals != null && corner.NormalIndex >= 0 && corner.NormalIndex < normals.Count)
                    {
                        normal = TransformNormal(transform, normals[corner.NormalIndex]);
                    }
                    else
                    {
                        normal = calculatedNormal;
                    }

                    //A glVertices listába minden csúcshoz hat értéket teszünk, az első három a pozíció, a következő három a normálvektor
                    glVertices.Add(position[0]);
                    glVertices.Add(position[1]);
                    glVertices.Add(position[2]);

                    glVertices.Add(normal[0]);
                    glVertices.Add(normal[1]);
                    glVertices.Add(normal[2]);

                    //Minden csúcshoz hozzáadjuk a szín négy komponensét
                    glColors.Add(faceColor[0]);
                    glColors.Add(faceColor[1]);
                    glColors.Add(faceColor[2]);
                    glColors.Add(faceColor[3]);

                    //Végül hozzáadjuk az aktuális vertex indexét a glIndices listához
                    //A glVertices.Count / 6 azért szerepel, mert minden vertexhez hat értéket tárolunk
                    glIndices.Add((uint)(glIndices.Count == 0 ? 0 : glVertices.Count / 6 - 1));
                }
            }
        }

        //egy adott csúcshoz tartozó pozíció- és normálindexet olvassa ki az XML indexlistájából,
        //majd egy Corner objektumban adja vissza őket
        //indices	-> A COLLADA <p> eleméből kiolvasott indexek, cornerIndex -> Hányadik csúcsot dolgozzuk fel, stride	-> Hány index tartozik egy csúcshoz
        //positionOffset ->	A pozícióindex helye az indexcsoportban, normalOffset -> A normálindex helye az indexcsoportban
        //positions	-> A pozícióvektorok listája, normals -> A normálvektorok listája, ha létezik
        private static Corner ReadCorner(
            int[] indices,
            int cornerIndex,
            int stride,
            int positionOffset,
            int normalOffset,
            List<float[]> positions,
            List<float[]> normals)
        {

            //Ez kiszámolja, hogy az indices tömbben hol kezdődik az aktuális csúcshoz tartozó indexcsoport
            int baseIndex = cornerIndex * stride;

            //A positionOffset megmondja, hogy az indexcsoporton belül hol található a pozíció indexe
            int positionIndex = indices[baseIndex + positionOffset];

            //alapértelmezésben nincs külön normál hozzárendelve a csúcshoz
            int normalIndex = -1;

            //ha felület tartalmaz normálforrást, akkor a normalOffset nem lesz negatív, és kiolvassuk a hozzá tartozó indexet
            if (normalOffset >= 0)
                normalIndex = indices[baseIndex + normalOffset];

            //Ellenőrizzük, hogy a pozícióindex érvényes-e
            if (positionIndex < 0 || positionIndex >= positions.Count)
                throw new Exception("Érvénytelen POSITION index.");

            //Ha van normálforrás, akkor ellenőrizzük, hogy a normálindex nem mutat-e a lista végén túlra
            if (normals != null && normalIndex >= normals.Count)
            {
                throw new Exception("Érvénytelen NORMAL index.");
            }

            //létrehozunk egy Corner objektumot, amely eltárolja a csúcshoz tartozó két indexet
            return new Corner(positionIndex, normalIndex);
        }


        //Ez a függvény a poligonokat háromszögekre bontja
        //polygon: az eredeti poligon csúcsai. Minden Corner egy csúcs pozíció- és normálindexét tárolja
        //triangles: ebbe a listába fogjuk elmenteni az előállított háromszögeket
        private static void AddPolygonTriangles(
            List<Corner> polygon,
            List<List<Corner>> triangles)
        {
            // nem nullatol indulunk, az első csúcsot minden háromszögben közös csúcsként használjuk

            for (int i = 1; i + 1 < polygon.Count; i++)
            {
                //Minden ciklusban létrehozunk egy három csúcsból álló listát, majd hozzáadjuk a triangles listához
                triangles.Add(new List<Corner>
                {
                    polygon[0],
                    polygon[i],
                    polygon[i + 1]
                });
            }
        }


        //a COLLADA-fájlból beolvasott csúcskoordinátákat átalakítjuk a modell transzformációs mátrixával
        //matrix: a 4×4-es transzformációs mátrix, amely az eltolást, forgatást és méretezést tartalmazza
        //position: az eredeti 3D-s koordináta, vagyis egy csúcs (x, y, z) pozíciója
        //A függvény egy új, három elemű float[] tömböt ad vissza: az átalakított koordinátát
        private static float[] TransformPosition(
            float[] matrix,
            float[] position)
        {

            //Az eredeti koordináták kiolvasása
            float x = position[0];
            float y = position[1];
            float z = position[2];

            //A homogén koordinátarendszer – w kiszámítása
            float w =
                matrix[3] * x +
                matrix[7] * y +
                matrix[11] * z +
                matrix[15];

            //A végén mindhárom koordinátát el kell osztanunk w-vel, Ezért ellenőrizzük, hogy nagyon közel van-e nullához, 
            //Ha w ennél kisebb abszolút értékű, akkor 1-re állítjuk
            if (Math.Abs(w) < 0.000001f)
                w = 1f;

            //Az új koordináták kiszámítása
            return new[]
            {
                (matrix[0] * x + matrix[4] * y +
                 matrix[8] * z + matrix[12]) / w,

                (matrix[1] * x + matrix[5] * y +
                 matrix[9] * z + matrix[13]) / w,

                (matrix[2] * x + matrix[6] * y +
                 matrix[10] * z + matrix[14]) / w
            };
        }

        //a normálvektorokat is megfelelően átalakítja, amikor a modellt eltoljuk, elforgatjuk vagy átméretezzük
        private static float[] TransformNormal(
            float[] matrix,
            float[] normal)
        {
            //A mátrix 3×3-as részének kiolvasása
            float a = matrix[0];
            float b = matrix[4];
            float c = matrix[8];

            float d = matrix[1];
            float e = matrix[5];
            float f = matrix[9];

            float g = matrix[2];
            float h = matrix[6];
            float i = matrix[10];

            //A kofaktormátrix elemeinek kiszámítása
            float c00 = e * i - f * h;
            float c01 = f * g - d * i;
            float c02 = d * h - e * g;

            float c10 = c * h - b * i;
            float c11 = a * i - c * g;
            float c12 = b * g - a * h;

            float c20 = b * f - c * e;
            float c21 = c * d - a * f;
            float c22 = a * e - b * d;

            //A determináns kiszámítása
            float determinant = a * c00 + b * c01 + c * c02;

            //Ha a determináns nagyon közel van nullához, nem tudjuk biztonságosan elvégezni az osztást vele
            if (Math.Abs(determinant) < 0.000001f)
                return Normalize(normal);

            //A normálvektor átalakítása
            float x =
                (c00 * normal[0] +
                 c01 * normal[1] +
                 c02 * normal[2]) / determinant;

            float y =
                (c10 * normal[0] +
                 c11 * normal[1] +
                 c12 * normal[2]) / determinant;

            float z =
                (c20 * normal[0] +
                 c21 * normal[1] +
                 c22 * normal[2]) / determinant;

            //Végül normalizáljuk az új normálvektort, a hosszát 1-re állítjuk, miközben az iránya változatlan marad
            return Normalize(new[] { x, y, z });
        }

        //egy háromszög felületi normálisvektorát számolja ki
        //A három paraméter a háromszög három csúcspontja, mindegyik egy háromelemű tömb
        private static float[] CalculateNormal(
            float[] p0,
            float[] p1,
            float[] p2)
        {
            //Két vektort számolunk a háromszögből
            //tt létrehozzuk az első vektort: p0-ból p1-be mutat
            float ax = p1[0] - p0[0];
            float ay = p1[1] - p0[1];
            float az = p1[2] - p0[2];

            //Ugyanezt csináljuk a másik irányba is
            float bx = p2[0] - p0[0];
            float by = p2[1] - p0[1];
            float bz = p2[2] - p0[2];

            //Itt a két vektor keresztszorzatát számoljuk ki
            //Mivel a két vektor a háromszög síkjában van, az eredmény a háromszög síkjára merőleges
            //lesz. Pontosan erre van szükségünk: ez a felületi normálisvektor
            return Normalize(new[]
            {
                ay * bz - az * by,
                az * bx - ax * bz,
                ax * by - ay * bx
            });
        }

        //egy vektort egységnyi hosszúságúvá alakít, miközben megtartja annak eredeti irányát
        private static float[] Normalize(float[] vector)
        {
            //Itt a háromdimenziós vektor hosszát számoljuk ki
            float length = MathF.Sqrt(
                vector[0] * vector[0] +
                vector[1] * vector[1] +
                vector[2] * vector[2]);

            //Ha a vektor hossza nulla vagy nagyon közel van a nullához, akkor nem tudjuk normálisan elvégezni a normalizálást
            //mert nullaval nem osztunk
            if (length < 0.000001f)
                return new[] { 0f, 1f, 0f };

            //Ha a vektor hossza nem nulla, akkor mindhárom koordinátát elosztjuk a teljes vektor hosszával
            return new[]
            {
                vector[0] / length,
                vector[1] / length,
                vector[2] / length
            };
        }

        

        private static float[] Identity()
        {
            return new[]
            {
                1f, 0f, 0f, 0f,
                0f, 1f, 0f, 0f,
                0f, 0f, 1f, 0f,
                0f, 0f, 0f, 1f
            };
        }

        //egy 4×4-es identitásmátrixot hoz létre és ad vissza
        private static float[] Multiply(float[] a, float[] b)
        {
            float[] result = new float[16];

            for (int column = 0; column < 4; column++)
            {
                for (int row = 0; row < 4; row++)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        result[column * 4 + row] +=
                            a[k * 4 + row] *
                            b[column * 4 + k];
                    }
                }
            }

            return result;
        }

        //egy 4×4-es forgatási mátrixot hoz létre. Ezzel tudjuk egy objektumot vagy annak
        //egy részét elforgatni egy adott tengely körül, egy adott szöggel
        //x, y, z: a forgatási tengely három koordinátája
        //angleDegrees: a forgatás szöge fokban
        private static float[] CreateRotation(
            float x,
            float y,
            float z,
            float angleDegrees)
        {
            //Kiszámoljuk a forgatási tengelyt reprezentáló vektor hosszát
            float length = MathF.Sqrt(x * x + y * y + z * z);

            //Ellenőrizzük, hogy érvényes-e a tengely
            //Ha a tengely hossza nulla vagy nagyon közel van hozzá, akkor nem tudunk körülötte értelmesen forgatni
            if (length < 0.000001f)
                return Identity();

            //A forgatási tengely normalizálása
            x /= length;
            y /= length;
            z /= length;

            //A szög átalakítása radiánba
            float angle = angleDegrees * MathF.PI / 180f;

            //előkészítjük az értékeket, amelyekre a forgatási mátrix elemeinek kiszámításához szükségünk lesz
            float c = MathF.Cos(angle);
            float s = MathF.Sin(angle);
            float t = 1f - c;

            //A forgatási mátrix létrehozása
            return new[]
            {
                t * x * x + c,
                t * x * y + s * z,
                t * x * z - s * y,
                0f,

                t * x * y - s * z,
                t * y * y + c,
                t * y * z + s * x,
                0f,

                t * x * z + s * y,
                t * y * z - s * x,
                t * z * z + c,
                0f,

                0f, 0f, 0f, 1f
            };
        }


        //Ha a kapott szöveg # jellel kezdődik, eltávolítja az első karaktert, például #cube → cube; különben változatlanul visszaadja
        private static string RemoveHash(string value)
        {
            return value.StartsWith("#")
                ? value.Substring(1)
                : value;
        }

        //A szöveget szóközök mentén feldarabolja, majd az elemeket float típusú számokká alakítja, és egy tömbben visszaadja
        private static float[] ParseFloats(string text)
        {
            return text
                .Split((char[])null,
                    StringSplitOptions.RemoveEmptyEntries)
                .Select(x => float.Parse(x, Culture))
                .ToArray();
        }

        //Ugyanezt végzi, csak az elemeket int típusú egész számokká alakítja
        private static int[] ParseInts(string text)
        {
            return text
                .Split((char[])null,
                    StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.Parse(x, Culture))
                .ToArray();
        }


        //a COLLADA reader által előállított geometriai adatokat feltölti az OpenGL bufferekbe, és létrehozza azt az OpenGL objektumot
        private static unsafe GlObject CreateOpenGlObject(
            GL Gl,
            List<float> glVertices,
            List<float> glColors,
            List<uint> glIndices)
        {
            uint vao = Gl.GenVertexArray();
            Gl.BindVertexArray(vao);

            uint vertices = Gl.GenBuffer();
            Gl.BindBuffer(BufferTargetARB.ArrayBuffer, vertices);

            float[] vertexArray = glVertices.ToArray();

            fixed (float* verticesPtr = vertexArray)
            {
                Gl.BufferData(
                    BufferTargetARB.ArrayBuffer,
                    (nuint)(vertexArray.Length * sizeof(float)),
                    verticesPtr,
                    BufferUsageARB.StaticDraw);
            }

         
            Gl.VertexAttribPointer(
                0,
                3,
                VertexAttribPointerType.Float,
                false,
                6 * sizeof(float),
                (void*)0);

            Gl.EnableVertexAttribArray(0);

            Gl.VertexAttribPointer(
                2,
                3,
                VertexAttribPointerType.Float,
                false,
                6 * sizeof(float),
                (void*)(3 * sizeof(float)));

            Gl.EnableVertexAttribArray(2);

            uint colors = Gl.GenBuffer();
            Gl.BindBuffer(BufferTargetARB.ArrayBuffer, colors);

            float[] colorArray = glColors.ToArray();

            fixed (float* colorsPtr = colorArray)
            {
                Gl.BufferData(
                    BufferTargetARB.ArrayBuffer,
                    (nuint)(colorArray.Length * sizeof(float)),
                    colorsPtr,
                    BufferUsageARB.StaticDraw);
            }

            Gl.VertexAttribPointer(
                1,
                4,
                VertexAttribPointerType.Float,
                false,
                4 * sizeof(float),
                (void*)0);

            Gl.EnableVertexAttribArray(1);

            uint indexBuffer = Gl.GenBuffer();
            Gl.BindBuffer(
                BufferTargetARB.ElementArrayBuffer,
                indexBuffer);

            uint[] indexArray = glIndices.ToArray();

            fixed (uint* indicesPtr = indexArray)
            {
                Gl.BufferData(
                    BufferTargetARB.ElementArrayBuffer,
                    (nuint)(indexArray.Length * sizeof(uint)),
                    indicesPtr,
                    BufferUsageARB.StaticDraw);
            }

            Gl.BindVertexArray(0);
            Gl.BindBuffer(BufferTargetARB.ArrayBuffer, 0);

            return new GlObject(
                vao,
                vertices,
                colors,
                indexBuffer,
                (uint)glIndices.Count,
                Gl);
        }
    }
}
